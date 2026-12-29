using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using YoutubeExplode.Channels;
using YoutubeExplode.Common;
using YoutubeExplode.Exceptions;
using YoutubeExplode.Playlists;
using YoutubeExplode.Videos;
using YoutubeExplode.Videos.ClosedCaptions;

namespace Suprsonic.YoutubeDownloader;

/// <summary>Suprsonic's API: one question, and its answer once there is one.</summary>
internal sealed class Api(string? key, HttpClient? http, string address)
{
    public const string Home = "https://suprsonic.ai/v1", Version = "0.2.0";
    private const int Tries = 4, MostVideos = 200;
    private static readonly HttpClient Shared = new();

    /// <summary>How long to wait before what could not be reached is tried again; tests shorten it.</summary>
    public TimeSpan Pause { get; set; } = TimeSpan.FromSeconds(2);

    public HttpClient Http => http ?? Shared;

    private sealed class Refusal
    {
        public volatile Tuple<Exception, DateTime>? Last;
    }

    /// <summary>Kept with the connection and not with the client, since many programs make a new client for every video.</summary>
    private static readonly ConditionalWeakTable<HttpClient, Refusal> Refusals = new();

    /// <summary>
    /// What YouTube said when it refused this machine as a whole (403 or 429, whatever the video), for ten minutes. Asking such a
    /// machine's YouTube again takes some ten seconds for every video and brings nothing.
    /// </summary>
    public Exception? Shut =>
        Refusals.TryGetValue(Http, out var refusal) && refusal.Last is { } last && DateTime.UtcNow < last.Item2 ? last.Item1 : null;

    /// <summary>Keeps a refusal of the whole machine. "Not a bot" is about one video: the next may be free.</summary>
    public void Refused(Exception why)
    {
        if (why is RequestLimitExceededException || (why is HttpRequestException && (why.Message.Contains("403") || why.Message.Contains("429"))))
            Refusals.GetValue(Http, _ => new Refusal()).Last = Tuple.Create(why, DateTime.UtcNow.AddMinutes(10));
    }

    public Task<Told> ListAsync(string link, CancellationToken cancellationToken) =>
        AskAsync("video/info", Write(json =>
        {
            json.WriteString("url", link);
            json.WriteNumber("max_videos", MostVideos);
        }), cancellationToken);

    /// <summary>
    /// Puts one question. A long video is asked for again until its file is ready: asking is free, and asking again for the
    /// same file never starts or charges a second one.
    /// </summary>
    public async Task<Told> AskAsync(string path, byte[]? body, CancellationToken cancellationToken, bool wait = true)
    {
        var failures = 0;
        while (true)
        {
            Answer got;
            try
            {
                got = await OnceAsync(path, body, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or IOException
                || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                if (++failures >= Tries)
                    throw new SuprsonicException("Suprsonic could not be reached: " + e.Message);
                await Task.Delay(TimeSpan.FromTicks(Pause.Ticks * failures), cancellationToken).ConfigureAwait(false);
                continue;
            }
            double again;
            if (got.Data is { } told)
            {
                if (!wait || told.Status != "processing")
                    return told;
                again = Math.Max(told.RetryAfter, 0.01);
                if (told.JobId is { } job)
                    body = Write(json => json.WriteString("job_id", job));
            }
            else if (got.Refusal is { Status: 429, RetryAfter: > 0 } busy)
                again = busy.RetryAfter;
            else
                throw got.Refusal!.Exception();
            await Task.Delay(TimeSpan.FromSeconds(again), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<Answer> OnceAsync(string path, byte[]? body, CancellationToken cancellationToken)
    {
        var mine = (string.IsNullOrWhiteSpace(key) ? Environment.GetEnvironmentVariable("SUPRSONIC_API_KEY") : key)?.Trim();
        if (string.IsNullOrEmpty(mine))
            throw new SuprsonicException("No API key. Set SUPRSONIC_API_KEY or pass one to YoutubeClient: a free one is at https://suprsonic.ai/get-api-key?utm_source=nuget&utm_medium=error");
        using var ask = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, address + "/" + path);
        ask.Headers.Authorization = new AuthenticationHeaderValue("Bearer", mine);
        ask.Headers.TryAddWithoutValidation("User-Agent", "youtube-downloader-dotnet/" + Version);
        if (body is not null)
            ask.Content = new ByteArrayContent(body) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } };
        using var response = await Http.SendAsync(ask, cancellationToken).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        try
        {
            using var json = JsonDocument.Parse(text);
            return Answer.Read(json.RootElement);
        }
        catch (JsonException)
        {
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
        }
    }

    /// <summary>Whether an address gives a file at all: YouTube also hands out addresses that it then refuses.</summary>
    public async Task<bool> AnswersAsync(string link, CancellationToken cancellationToken)
    {
        using var ask = new HttpRequestMessage(HttpMethod.Get, link);
        ask.Headers.Range = new RangeHeaderValue(0, 1);
        using var response = await Http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        return response.IsSuccessStatusCode && response.Content.Headers.ContentLength is > 0 and <= 2;
    }

    public static byte[] Write(Action<Utf8JsonWriter> fields)
    {
        using var to = new MemoryStream();
        using (var json = new Utf8JsonWriter(to))
        {
            json.WriteStartObject();
            fields(json);
            json.WriteEndObject();
        }
        return to.ToArray();
    }
}

internal readonly record struct Answer(Told? Data, Refusal? Refusal)
{
    public static Answer Read(JsonElement said)
    {
        if (said.Is("success") is not { } success || success.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new JsonException();
        if (success.GetBoolean())
            return new Answer(new Told(said.Is("data"), (int)(said.Number("credits_used") ?? 0)), null);
        var why = said.Is("error");
        var status = (int)(why.Number("status") ?? 0);
        var message = why.Text("detail") ?? why.Text("title") ?? "Suprsonic gave no reason";
        return new Answer(null, new Refusal(status, why.Text("code") ?? (status == (int)HttpStatusCode.PaymentRequired ? "insufficient_credits" : null),
            status == (int)HttpStatusCode.Unauthorized ? "Suprsonic refused the API key: " + message : message,
            why.Text("payment_url"), why.Is("is_retriable")?.ValueKind == JsonValueKind.True, why.Number("retry_after_seconds") ?? 0));
    }
}

/// <summary>What the API tells of a video, a list or a file.</summary>
internal sealed class Told
{
    public Told(JsonElement? data, int credits)
    {
        Credits = credits;
        Url = data.Text("url");
        Title = data.Text("title");
        Uploader = data.Text("uploader");
        ChannelId = data.Text("channel_id");
        UploadDate = data.Text("upload_date");
        Views = (long)(data.Number("view_count") ?? 0);
        Duration = data.Number("duration_seconds") is { } seconds ? TimeSpan.FromSeconds(seconds) : null;
        Thumbnail = data.Text("thumbnail_url");
        Status = data.Text("status");
        JobId = data.Text("job_id");
        RetryAfter = data.Number("retry_after_seconds") ?? 0;
        DownloadUrl = data.Text("download_url");
        ExpiresAt = DateTimeOffset.TryParse(data.Text("expires_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
        Filename = data.Text("filename");
        Quality = data.Text("quality");
        Secret = data.Text("secret");
        if (data.Is("captions_languages") is { ValueKind: JsonValueKind.Array } languages)
            CaptionLanguages = [.. languages.EnumerateArray().Select(one => one.GetString() ?? "").Where(one => one.Length > 0)];
        if (data.Is("captions") is { ValueKind: JsonValueKind.Object } spoken && spoken.Is("lines") is { ValueKind: JsonValueKind.Array } lines)
            Captions = new Spoken(((JsonElement?)spoken).Text("language") ?? "", spoken.Is("automatic")?.ValueKind == JsonValueKind.True,
                [.. lines.EnumerateArray().Select(one => Line(one))]);
        if (data?.Is("videos") is { ValueKind: JsonValueKind.Array } videos)
            Videos = [.. videos.EnumerateArray().Select(one => new Told(one, 0))];
    }

    public string? Url, Title, Uploader, ChannelId, UploadDate, Thumbnail, Status, JobId, DownloadUrl, Filename, Quality, Secret;
    public long Views;
    public TimeSpan? Duration;
    public double RetryAfter;
    public DateTimeOffset? ExpiresAt;
    public int Credits;
    public IReadOnlyList<Told> Videos = [];
    public IReadOnlyList<string> CaptionLanguages = [];
    public Spoken? Captions;

    public Author Author => new(new ChannelId(ChannelId ?? ""), Uploader ?? "");

    public IReadOnlyList<Thumbnail> Thumbnails => Thumbnail is null ? [] : [new Thumbnail(Thumbnail, new Resolution(480, 360))];

    public Video Video(string link) => new(Id(link), Title ?? "", Author,
        DateTimeOffset.TryParse(UploadDate, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var day) ? day : default,
        "", Duration, false, Pictures(link), [], new Engagement(Views, 0, 0));

    public IReadOnlyList<PlaylistVideo> Entries(PlaylistId list) =>
    [
        .. Videos.Select(one => new PlaylistVideo(list, Id(one.Url ?? ""), one.Title ?? "",
            new Author(new ChannelId(ChannelId ?? ""), one.Uploader ?? Uploader ?? ""), one.Duration, one.Pictures(one.Url ?? ""))),
    ];

    public VideoFile File() => new()
    {
        Url = DownloadUrl ?? "", ExpiresAt = ExpiresAt, Name = Filename, Title = Title, Duration = Duration, Quality = Quality, Credits = Credits,
    };

    private static ClosedCaption Line(JsonElement line)
    {
        double start = line.Number("start") ?? 0, end = line.Number("end") ?? start;
        return new ClosedCaption(((JsonElement?)line).Text("text") ?? "", TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(Math.Max(0, end - start)), []);
    }

    /// <summary>YouTube's own id, or for another site the link itself, which every call here takes too.</summary>
    private static VideoId Id(string link) => VideoId.TryParse(link) ?? new VideoId(link);

    private IReadOnlyList<Thumbnail> Pictures(string link) => Thumbnail is null && VideoId.TryParse(link) is { } id
        ? [new Thumbnail($"https://img.youtube.com/vi/{id}/hqdefault.jpg", new Resolution(480, 360))]
        : Thumbnails;
}

internal static class Json
{
    public static JsonElement? Is(this JsonElement? from, string name) =>
        from is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var value) ? value : null;

    public static JsonElement? Is(this JsonElement from, string name) => ((JsonElement?)from).Is(name);

    public static string? Text(this JsonElement? from, string name) =>
        from.Is(name) is { ValueKind: JsonValueKind.String } s && s.GetString() is { Length: > 0 } text ? text : null;

    public static double? Number(this JsonElement? from, string name) =>
        from.Is(name) is { ValueKind: JsonValueKind.Number } n ? n.GetDouble() : null;

    public static double? Number(this JsonElement from, string name) => ((JsonElement?)from).Number(name);
}
