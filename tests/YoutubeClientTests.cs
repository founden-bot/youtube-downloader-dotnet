using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Suprsonic.YoutubeDownloader;
using Xunit;
using YoutubeExplode.Common;
using YoutubeExplode.Exceptions;
using YoutubeExplode.Videos.ClosedCaptions;
using YoutubeExplode.Videos.Streams;

/// <summary>Suprsonic and the file's address, on this machine alone.</summary>
internal sealed class Fake : HttpMessageHandler
{
    public static readonly byte[] File = Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7)).ToArray();
    public readonly List<string> Asked = [];
    public readonly Queue<string> Answers = new();
    public int Breaks;

    public static string Done(string more = "") =>
        """{"success":true,"data":{"status":"done","download_url":"https://files.test/f","filename":"Me_at_the_zoo.mp4","title":"Me at the zoo","quality":"1080p","duration_seconds":19,"expires_at":"2026-12-25T12:00:00Z","job_id":"j1" MORE},"credits_used":3}"""
            .Replace("MORE", more);

    public static string No(int status, string code, string detail, string more = "") =>
        $$"""{"success":false,"data":null,"error":{"status":{{status}},"code":"{{code}}","title":"No","detail":"{{detail}}"{{more}}} }""";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri!.Host == "files.test")
        {
            var from = (int)(request.Headers.Range?.Ranges.First().From ?? 0);
            Asked.Add("file from " + from);
            var rest = File.Skip(from).ToArray();
            var body = Breaks-- > 0 ? new Broken(rest.Take(100_000).ToArray()) : new MemoryStream(rest);
            return new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            {
                Content = new StreamContent(body) { Headers = { ContentLength = rest.Length } },
            };
        }
        if (request.RequestUri.Host != "suprsonic.ai")
        {
            Asked.Add("youtube");
            return new HttpResponseMessage((HttpStatusCode)429);
        }
        Assert.Equal("Bearer omk_test", request.Headers.Authorization!.ToString());
        Asked.Add(request.RequestUri.AbsolutePath + " " + (request.Content is null ? "" : await request.Content.ReadAsStringAsync()));
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Answers.Dequeue()) };
    }

    /// <summary>A connection that ends too soon.</summary>
    private sealed class Broken(byte[] some) : MemoryStream(some)
    {
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Position < Length ? await base.ReadAsync(buffer, offset, count, cancellationToken) : throw new IOException("reset");
    }
}

public class YoutubeClientTests
{
    private const string Zoo = "https://www.youtube.com/watch?v=jNQXAC9IVRw";
    private readonly Fake _web = new();
    private readonly YoutubeClient youtube;
    private readonly string _path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

    public YoutubeClientTests()
    {
        youtube = new YoutubeClient("omk_test", new HttpClient(_web));
        youtube.Videos.Api.Pause = TimeSpan.FromMilliseconds(1);
    }

    [Fact]
    public async Task The_readme_of_YoutubeExplode_with_one_line_changed()
    {
        _web.Answers.Enqueue(Fake.Done());
        var streamManifest = await youtube.Videos.Streams.GetManifestAsync(Zoo);
        var streamInfo = streamManifest.GetMuxedStreams().GetWithHighestVideoQuality();
        Assert.Empty(_web.Asked); // choosing is free
        using var stream = await youtube.Videos.Streams.GetAsync(streamInfo);
        using var saved = new MemoryStream();
        await stream.CopyToAsync(saved);
        Assert.Equal(Fake.File, saved.ToArray());
        Assert.Equal(["""/v1/video/download {"url":"https://www.youtube.com/watch?v=jNQXAC9IVRw","quality":"1080","format":"mp4"}""", "file from 0"], _web.Asked);
    }

    [Fact]
    public async Task Picture_and_sound_chosen_apart_are_one_file()
    {
        _web.Answers.Enqueue(Fake.Done());
        var streams = await youtube.Videos.Streams.GetManifestAsync("jNQXAC9IVRw");
        var sound = streams.GetAudioStreams().Where(s => s.Container == Container.Mp4).GetWithHighestBitrate();
        var picture = streams.GetVideoOnlyStreams().Where(s => s.Container == Container.Mp4).First(s => s.VideoQuality.Label == "720p");
        var file = await youtube.Videos.DownloadAsync([streams.GetAudioOnlyStreams().Single(), picture], new ConversionRequestBuilder(_path + ".mp4").Build());
        Assert.NotNull(sound);
        Assert.Equal(3, file.Credits);
        Assert.Equal(["""/v1/video/download {"url":"https://www.youtube.com/watch?v=jNQXAC9IVRw","quality":"720","format":"mp4"}""", "file from 0"], _web.Asked);
    }

    [Fact]
    public async Task A_long_video_is_waited_for_and_a_broken_connection_goes_on()
    {
        _web.Answers.Enqueue("""{"success":true,"data":{"status":"processing","job_id":"j1","retry_after_seconds":0.01}}""");
        _web.Answers.Enqueue(Fake.No(429, "rate_limited", "wait", ""","retry_after_seconds":0.01"""));
        _web.Answers.Enqueue(Fake.Done());
        _web.Breaks = 2;
        double last = 0;
        var file = await youtube.Videos.DownloadAsync(Zoo, _path + ".mp3", new Now(p => last = p));
        Assert.Equal(1, last);
        Assert.Equal(Fake.File, File.ReadAllBytes(file.Path!));
        Assert.False(File.Exists(file.Path + ".part"));
        Assert.Equal(("Me at the zoo", "1080p", TimeSpan.FromSeconds(19)), (file.Title, file.Quality, file.Duration));
        Assert.Equal(
            [
                """/v1/video/download {"url":"https://www.youtube.com/watch?v=jNQXAC9IVRw","quality":"1080","format":"mp3"}""",
                """/v1/video/download {"job_id":"j1"}""", """/v1/video/download {"job_id":"j1"}""",
                "file from 0", "file from 100000", "file from 200000",
            ], _web.Asked);
        File.Delete(file.Path!);
    }

    [Fact]
    public async Task The_converters_choices_and_a_part_of_a_video()
    {
        _web.Answers.Enqueue(Fake.Done());
        await youtube.Videos.DownloadAsync("https://www.tiktok.com/@a/video/1", _path, o => o
            .SetContainer("mp4").SetPreset(ConversionPreset.UltraFast).SetFFmpegPath("path/to/ffmpeg")
            .SetQuality("480p").SetPart(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(90)));
        Assert.Equal("""/v1/video/download {"url":"https://www.tiktok.com/@a/video/1","quality":"480","format":"mp4","start_seconds":30,"end_seconds":90}""", _web.Asked[0]);
        await Assert.ThrowsAsync<ArgumentException>(() => youtube.Videos.DownloadAsync(Zoo, "video.webm").AsTask());
        File.Delete(_path);
    }

    [Fact]
    public async Task An_address_is_asked_for_and_never_made_by_reading_a_property()
    {
        _web.Answers.Enqueue(Fake.Done());
        var sound = (await youtube.Videos.Streams.GetManifestAsync(Zoo)).GetAudioStreams().GetWithHighestBitrate();
        Assert.Contains("GetUrlAsync", Assert.Throws<NotSupportedException>(() => sound.Url).Message);
        Assert.Empty(_web.Asked);
        Assert.Equal("https://files.test/f", await youtube.Videos.Streams.GetUrlAsync(sound));
    }

    [Fact]
    public async Task A_stream_can_be_sought_in()
    {
        _web.Answers.Enqueue(Fake.Done());
        var one = (await youtube.Videos.Streams.GetManifestAsync(Zoo)).GetMuxedStreams().First();
        using var stream = await youtube.Videos.Streams.GetAsync(one);
        Assert.Equal((true, 300_000L), (stream.CanSeek, stream.Length));
        stream.Position = 299_990;
        var end = new byte[100];
        Assert.Equal(10, stream.Read(end, 0, 100));
        Assert.Equal(Fake.File.Skip(299_990), end.Take(10));
        Assert.Equal(0, stream.Read(end, 0, 100));
    }

    [Fact]
    public async Task Errors_are_caught_as_YoutubeExplodes_are()
    {
        _web.Answers.Enqueue(Fake.No(404, "video_private", "This video is private."));
        var gone = await Assert.ThrowsAnyAsync<VideoUnavailableException>(() => youtube.Videos.GetFileAsync(Zoo).AsTask());
        Assert.Equal("video_private", ((ISuprsonicError)gone).Code);

        _web.Answers.Enqueue(Fake.No(402, "", "Not enough credits.", ""","payment_url":"https://suprsonic.ai/buy" """));
        var paid = await Assert.ThrowsAnyAsync<YoutubeExplodeException>(() => youtube.Videos.GetFileAsync(Zoo).AsTask());
        Assert.Equal("Not enough credits. https://suprsonic.ai/buy", paid.Message);
        Assert.Equal("insufficient_credits", ((ISuprsonicError)paid).Code);

        var none = new YoutubeClient(" ", new HttpClient(_web));
        Environment.SetEnvironmentVariable("SUPRSONIC_API_KEY", null);
        Assert.Contains("get-api-key", (await Assert.ThrowsAsync<SuprsonicException>(() => none.Videos.GetFileAsync(Zoo).AsTask())).Message);
    }

    [Fact]
    public async Task Your_own_connection_first_and_Suprsonic_where_YouTube_refuses_it()
    {
        _web.Answers.Enqueue(Fake.Done());
        youtube.OwnConnectionFirst = true;
        Assert.Equal("https://files.test/f", (await youtube.Videos.GetFileAsync(Zoo)).Url);
        Assert.Equal("youtube", _web.Asked[0]);
        Assert.StartsWith("/v1/video/download", _web.Asked[_web.Asked.Count - 1]);
    }

    [Fact]
    public async Task Details_playlists_and_channels_in_YoutubeExplodes_types()
    {
        _web.Answers.Enqueue("""{"success":true,"data":{"title":"Me at the zoo","uploader":"jawed","duration_seconds":19,"upload_date":"2005-04-24","view_count":452552860,"thumbnail_url":"https://i.test/1.jpg"}}""");
        var video = await youtube.Videos.GetAsync(Zoo);
        Assert.Equal(("jNQXAC9IVRw", "Me at the zoo", "jawed", 2005), (video.Id.Value, video.Title, video.Author.ChannelTitle, video.UploadDate.Year));
        Assert.Equal((452552860, TimeSpan.FromSeconds(19)), (video.Engagement.ViewCount, video.Duration));

        const string list = """{"success":true,"data":{"title":"jawed - Videos","uploader":"jawed","channel_id":"UC4QobU6STFB0P71PMvOGN5A","videos":[{"url":"https://www.youtube.com/watch?v=jNQXAC9IVRw","title":"Me at the zoo","duration_seconds":19},{"url":"https://www.tiktok.com/@a/video/1","title":"b"}]}}""";
        for (var i = 0; i < 4; i++)
            _web.Answers.Enqueue(list);
        var channel = await youtube.Channels.GetByHandleAsync("@jawed");
        Assert.Equal(("UC4QobU6STFB0P71PMvOGN5A", "jawed"), (channel.Id.Value, channel.Title));
        var uploads = await youtube.Channels.GetUploadsAsync(channel.Id);
        Assert.Equal(["jNQXAC9IVRw", "https://www.tiktok.com/@a/video/1"], uploads.Select(v => v.Id.Value));
        Assert.Single(await youtube.Playlists.GetVideosAsync("PLbpi6ZahtOH6Ar_3GPy3workNGzATlLn4").CollectAsync(1));
        await foreach (var batch in youtube.Playlists.GetVideoBatchesAsync("https://www.youtube.com/playlist?list=PLbpi6ZahtOH6Ar_3GPy3workNGzATlLn4"))
            Assert.Equal(2, batch.Items.Count);
        Assert.Contains("https://www.youtube.com/@jawed", _web.Asked[1]);
        Assert.Contains("https://www.youtube.com/channel/UC4QobU6STFB0P71PMvOGN5A", _web.Asked[2]);
        Assert.Contains("playlist?list=PLbpi6ZahtOH6Ar_3GPy3workNGzATlLn4", _web.Asked[3]);
    }

    [Fact]
    public async Task A_delivery_is_read_only_when_Suprsonic_signed_it()
    {
        _web.Answers.Enqueue("""{"success":true,"data":{"status":"processing","job_id":"j9"}}""");
        Assert.Equal("j9", await youtube.Videos.SendToAsync("https://your-app.com/hook", Zoo, new() { Quality = "720" }));
        Assert.EndsWith(""""quality":"720","format":"mp4","webhook_url":"https://your-app.com/hook"}"""", _web.Asked[0]);

        var secret = "whsec_" + Convert.ToBase64String(Encoding.UTF8.GetBytes("a secret of thirty-two characters"));
        const string body = """{"type":"video.download.done","data":{"job_id":"j9","url":"https://youtu.be/jNQXAC9IVRw","download_url":"https://files.test/f","quality":"720p"},"credits_used":3}""";
        var stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes("a secret of thirty-two characters"));
        var headers = new Dictionary<string, string>
        {
            ["webhook-id"] = "m1", ["webhook-timestamp"] = stamp,
            ["webhook-signature"] = "v1,no v1," + Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes($"m1.{stamp}.{body}"))),
        };
        string? Header(string name) => headers.TryGetValue(name, out var value) ? value : null;
        var got = VideoDelivery.Read(body, Header, secret)!;
        Assert.Equal(("m1", "j9", "https://files.test/f", 3), (got.Id, got.JobId, got.File!.Url, got.File.Credits));
        Assert.Null(VideoDelivery.Read(body + " ", Header, secret));
        headers["webhook-timestamp"] = "1700000000";
        Assert.Null(VideoDelivery.Read(body, Header, secret));

        var failed = """{"type":"video.download.failed","data":{"job_id":"j9"},"error":{"code":"video_not_found","message":"Gone.","is_retriable":false}}""";
        stamp = headers["webhook-timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        headers["webhook-signature"] = "v1," + Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes($"m1.{stamp}.{failed}")));
        Assert.IsType<VideoNotAvailableException>(VideoDelivery.Read(failed, Header, secret)!.Error);
    }

    private static string Said(string language, string more = "", string languages = """ "en-eEY6OEpapPo","de","pt-BR" """) =>
        """{"success":true,"data":{"title":"Me at the zoo","captions":{"language":"LANG","automatic":false,"lines":[{"start":1.2,"end":3.36,"text":"All right, so here we are"},{"start":3661.5,"end":3662,"text":"a --> b"}]},"captions_languages":[ALL] MORE},"credits_used":1}"""
            .Replace("LANG", language).Replace("ALL]", languages + "]").Replace("MORE", more);

    [Fact]
    public async Task Captions_YouTube_refuses_come_through_Suprsonic_in_YoutubeExplodes_types()
    {
        _web.Answers.Enqueue(Said("en-eEY6OEpapPo"));
        _web.Answers.Enqueue(Said("de"));
        var manifest = await youtube.Videos.ClosedCaptions.GetManifestAsync(Zoo);
        Assert.Equal("youtube", _web.Asked[0]); // free where YouTube answers this machine
        Assert.Equal("""/v1/video/info {"url":"https://www.youtube.com/watch?v=jNQXAC9IVRw","captions":"original","caption_times":true}""", _web.Asked[_web.Asked.Count - 1]);
        Assert.Equal(["en", "de", "pt-BR"], manifest.Tracks.Select(t => t.Language.Code));
        Assert.Equal(("English", false), (manifest.GetByLanguage("en").Language.Name, manifest.GetByLanguage("en").IsAutoGenerated));

        var asked = _web.Asked.Count;
        var spoken = await youtube.Videos.ClosedCaptions.GetAsync(manifest.GetByLanguage("en"));
        Assert.Equal(asked, _web.Asked.Count); // the spoken language came with the list
        Assert.Equal("All right, so here we are", spoken.GetByTime(TimeSpan.FromSeconds(2)).Text);
        Assert.Equal((1200, 2160), ((int)spoken.Captions[0].Offset.TotalMilliseconds, (int)Math.Round(spoken.Captions[0].Duration.TotalMilliseconds)));

        var german = manifest.GetByLanguage("de");
        await youtube.Videos.ClosedCaptions.GetAsync(german);
        double last = 0;
        await youtube.Videos.ClosedCaptions.DownloadAsync(german, _path, new Now(p => last = p));
        Assert.Equal((1, asked + 1), (last, _web.Asked.Count)); // read twice, asked once
        Assert.Contains("""captions":"de",""", _web.Asked[asked]);
        Assert.Equal(
            "1\n00:00:01,200 --> 00:00:03,360\nAll right, so here we are\n\n2\n01:01:01,500 --> 01:01:02,000\na -> b\n\n",
            File.ReadAllText(_path).Replace("\r\n", "\n"));
        File.Delete(_path);
    }

    [Fact]
    public async Task A_machine_YouTube_refuses_altogether_does_not_ask_it_at_every_video()
    {
        var http = new HttpClient(_web);
        var first = new YoutubeClient("omk_test", http);
        var next = new YoutubeClient("omk_test", http) { OwnConnectionFirst = true }; // many programs make one for every video
        _web.Answers.Enqueue(Said("en", languages: "\"en\""));
        _web.Answers.Enqueue(Said("en", languages: "\"en\""));
        _web.Answers.Enqueue(Fake.Done());
        await first.Videos.ClosedCaptions.GetManifestAsync(Zoo);
        var asked = _web.Asked.Count(one => one == "youtube");
        Assert.True(asked > 0);
        Assert.Equal("en", (await next.Videos.ClosedCaptions.GetManifestAsync("dQw4w9WgXcQ")).Tracks.Single().Language.Code);
        await next.Videos.GetFileAsync(Zoo);
        Assert.Equal(asked, _web.Asked.Count(one => one == "youtube"));

        Assert.Null(youtube.Videos.Api.Shut); // another connection may still be let in
        var other = new Api("omk_test", new HttpClient(_web), Api.Home);
        other.Refused(new VideoUnavailableException("Sign in to confirm you're not a bot.")); // one video's own refusal
        Assert.Null(other.Shut);
    }

    [Fact]
    public async Task Captions_from_other_sites_none_at_all_and_a_track_of_YouTubes_own()
    {
        _web.Answers.Enqueue("""{"success":true,"data":{"title":"b","captions":null,"captions_languages":[]},"credits_used":1}""");
        Assert.Empty((await youtube.Videos.ClosedCaptions.GetManifestAsync("https://www.tiktok.com/@a/video/1")).Tracks);
        Assert.Single(_web.Asked); // YouTube is not asked about a TikTok

        _web.Answers.Enqueue(Said("nl"));
        var own = new ClosedCaptionTrackInfo("https://www.youtube.com/api/timedtext?v=jNQXAC9IVRw&lang=nl", new Language("nl", "Dutch"), false);
        Assert.Equal(2, (await youtube.Videos.ClosedCaptions.GetAsync(own)).Captions.Count);
        Assert.EndsWith("""{"url":"https://www.youtube.com/watch?v=jNQXAC9IVRw","captions":"nl","caption_times":true}""", _web.Asked[_web.Asked.Count - 1]);

        _web.Answers.Enqueue(Fake.No(402, "", "Not enough credits.", ""","payment_url":"https://suprsonic.ai/buy" """));
        var both = await Assert.ThrowsAsync<SuprsonicException>(() => youtube.Videos.ClosedCaptions.GetManifestAsync(Zoo).AsTask());
        Assert.StartsWith("YouTube refused this machine (", both.Message);
        Assert.EndsWith("Not enough credits. https://suprsonic.ai/buy", both.Message);
        Assert.Equal(("insufficient_credits", "https://suprsonic.ai/buy"), (both.Code, both.PaymentUrl));
    }

    private sealed class Now(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
