using System.Globalization;
using System.Net.Http;
using YoutubeExplode.Videos;
using YoutubeExplode.Videos.Streams;

namespace Suprsonic.YoutubeDownloader;

/// <summary>Videos, with the calls of YoutubeExplode and YoutubeExplode.Converter.</summary>
public class VideoClient
{
    private readonly YoutubeClient _client;
    private readonly global::YoutubeExplode.YoutubeClient _own;

    internal VideoClient(Api api, YoutubeClient client, global::YoutubeExplode.YoutubeClient own)
    {
        (Api, _client, _own) = (api, client, own);
        Streams = new StreamClient(this, own);
        ClosedCaptions = new ClosedCaptionClient(api, own);
    }

    internal Api Api { get; }

    /// <summary>A video's files as streams.</summary>
    public StreamClient Streams { get; }

    /// <summary>Captions and transcripts: free where YouTube gives them to your own connection, through Suprsonic where it does not.</summary>
    public ClosedCaptionClient ClosedCaptions { get; }

    /// <summary>What is known of a video, by its link or its YouTube id (1 credit).</summary>
    public async ValueTask<Video> GetAsync(string videoId, CancellationToken cancellationToken = default)
    {
        var link = Link(videoId);
        var said = await Api.AskAsync("video/info", Api.Write(json => json.WriteString("url", link)), cancellationToken).ConfigureAwait(false);
        return said.Video(link);
    }

    /// <summary>
    /// Saves a video as one file with picture and sound, or its sound alone when the file is named .mp3 or .m4a.
    /// </summary>
    /// <returns>What was saved, and what it cost.</returns>
    public ValueTask<VideoFile> DownloadAsync(
        string videoId, string outputFilePath, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        DownloadAsync(videoId, new ConversionRequestBuilder(outputFilePath).Build(), progress, cancellationToken);

    /// <summary>The same with your choices: <c>o => o.SetQuality("720")</c>.</summary>
    public ValueTask<VideoFile> DownloadAsync(
        string videoId, string outputFilePath, Action<ConversionRequestBuilder> configure,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var builder = new ConversionRequestBuilder(outputFilePath);
        configure(builder);
        return DownloadAsync(videoId, builder.Build(), progress, cancellationToken);
    }

    /// <summary>The same with choices made before.</summary>
    public async ValueTask<VideoFile> DownloadAsync(
        string videoId, ConversionRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        await SaveAsync(new Ask(Link(videoId), request.Options), request.OutputFilePath, progress, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Saves what you chose from a manifest. A picture and a sound chosen apart are one file here, made and charged once.
    /// </summary>
    public async ValueTask<VideoFile> DownloadAsync(
        IReadOnlyList<IStreamInfo> streamInfos, ConversionRequest request,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var chosen = streamInfos.OfType<IVideoStreamInfo>().Cast<IStreamInfo>().Concat(streamInfos).OfType<IAsked>().FirstOrDefault()
            ?? throw new ArgumentException("Choose the streams from this client's own GetManifestAsync.", nameof(streamInfos));
        var options = request.Options;
        if (options.Format == "mp4")
            options = new DownloadOptions { Quality = chosen.Ask.Options.Quality, Format = chosen.Ask.Options.Format, Start = options.Start, End = options.End };
        return await SaveAsync(new Ask(chosen.Ask.Link, options), request.OutputFilePath, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Has a file made and answers with its address, which works for an hour: 3 credits a video, 2 its sound. A long video
    /// is waited for, and asking again for the same file within the hour costs nothing.
    /// </summary>
    public async ValueTask<VideoFile> GetFileAsync(
        string videoId, DownloadOptions? options = null, CancellationToken cancellationToken = default) =>
        await FileAsync(new Ask(Link(videoId), options), cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Has a file made and its address sent to your server (<see cref="VideoDelivery" />), so nothing waits for a long video.
    /// </summary>
    /// <returns>The job's id, which the delivery names too.</returns>
    public async ValueTask<string> SendToAsync(
        string webhookUrl, string videoId, DownloadOptions? options = null, CancellationToken cancellationToken = default)
    {
        var said = await Api.AskAsync("video/download", new Ask(Link(videoId), options).Json(webhookUrl), cancellationToken, wait: false)
            .ConfigureAwait(false);
        return said.JobId ?? "";
    }

    internal async Task<VideoFile> FileAsync(Ask ask, CancellationToken cancellationToken)
    {
        if (await FreeAsync(ask, cancellationToken).ConfigureAwait(false) is { } free)
            return new VideoFile { Url = free.Url, Quality = ask.Options.Quality };
        return (await Api.AskAsync("video/download", ask.Json(), cancellationToken).ConfigureAwait(false)).File();
    }

    internal async Task<Stream> OpenAsync(Ask ask, CancellationToken cancellationToken) =>
        await FreeAsync(ask, cancellationToken).ConfigureAwait(false) is { } free
            ? await _own.Videos.Streams.GetAsync(free, cancellationToken).ConfigureAwait(false)
            : await OpenAsync(await FileAsync(ask, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    private Task<Stream> OpenAsync(VideoFile file, CancellationToken cancellationToken) =>
        FileStreamOnline.OpenAsync(Api.Http, file.Url, Api.Pause, cancellationToken);

    /// <summary>The stream YouTube gives this machine by itself, when it is what was asked for and its bytes really come.</summary>
    private async Task<IStreamInfo?> FreeAsync(Ask ask, CancellationToken cancellationToken)
    {
        if (!_client.OwnConnectionFirst || Api.Shut is not null || ask.Options.Start is not null || ask.Options.Format == "mp3" || VideoId.TryParse(ask.Link) is not { } id)
            return null;
        try
        {
            var all = await _own.Videos.Streams.GetManifestAsync(id, cancellationToken).ConfigureAwait(false);
            var chosen = ask.Options.Format == "m4a"
                ? all.GetAudioOnlyStreams().Where(s => s.Container == Container.Mp4).TryGetWithHighestBitrate()
                : all.GetMuxedStreams().FirstOrDefault(s => s.Container == Container.Mp4
                    && s.VideoQuality.MaxHeight.ToString(CultureInfo.InvariantCulture) == ask.Options.Quality);
            return chosen is not null && await Api.AnswersAsync(chosen.Url, cancellationToken).ConfigureAwait(false) ? chosen : null;
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            Api.Refused(e);
            return null; // whatever YouTube says to this machine is only a reason to go on
        }
    }

    internal async Task<VideoFile> SaveAsync(Ask ask, string path, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        VideoFile file;
        Stream from;
        if (await FreeAsync(ask, cancellationToken).ConfigureAwait(false) is { } free)
        {
            file = new VideoFile { Url = free.Url, Quality = ask.Options.Quality };
            from = await _own.Videos.Streams.GetAsync(free, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            file = (await Api.AskAsync("video/download", ask.Json(), cancellationToken).ConfigureAwait(false)).File();
            from = await OpenAsync(file, cancellationToken).ConfigureAwait(false);
        }
        // Under a name of its own until it is whole, so a program that reads the folder never finds half a video.
        var part = path + ".part";
        try
        {
            using (from)
            using (var to = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                await CopyAsync(from, to, progress, cancellationToken).ConfigureAwait(false);
            File.Delete(path);
            File.Move(part, path);
        }
        catch
        {
            File.Delete(part);
            throw;
        }
        file.Path = path;
        return file;
    }

    internal static async Task CopyAsync(Stream from, Stream to, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        long done = 0, size = from.Length;
        for (int n; (n = await from.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0;)
        {
            await to.WriteAsync(buffer, 0, n, cancellationToken).ConfigureAwait(false);
            if (size > 0)
                progress?.Report(Math.Min(1.0, (double)(done += n) / size));
        }
        progress?.Report(1.0);
    }

    internal static string Link(string video) =>
        VideoId.TryParse(video) is { } id ? "https://www.youtube.com/watch?v=" + id.Value : video;
}

/// <summary>A video's files as streams, with the calls of YoutubeExplode.</summary>
public class StreamClient
{
    private readonly VideoClient _videos;
    private readonly global::YoutubeExplode.YoutubeClient _own;

    internal StreamClient(VideoClient videos, global::YoutubeExplode.YoutubeClient own) => (_videos, _own) = (videos, own);

    /// <summary>
    /// The files a video can be had as: 720p, 1080p, 480p and 360p with picture and sound, and its sound alone. Choosing
    /// is free and asks nothing: a file is made, and charged, when you ask for its stream or its address.
    /// </summary>
    public ValueTask<StreamManifest> GetManifestAsync(string videoId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new ValueTask<StreamManifest>(new StreamManifest(Offered.For(VideoClient.Link(videoId))));
    }

    /// <summary>The file as a stream. It can be sought in, and goes on where it stopped when its connection breaks.</summary>
    public async ValueTask<Stream> GetAsync(IStreamInfo streamInfo, CancellationToken cancellationToken = default) =>
        streamInfo is IAsked one
            ? await _videos.OpenAsync(one.Ask, cancellationToken).ConfigureAwait(false)
            : await _own.Videos.Streams.GetAsync(streamInfo, cancellationToken).ConfigureAwait(false);

    /// <summary>Copies the file to a stream of yours.</summary>
    public async ValueTask CopyToAsync(
        IStreamInfo streamInfo, Stream destination, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        using var from = await GetAsync(streamInfo, cancellationToken).ConfigureAwait(false);
        await VideoClient.CopyAsync(from, destination, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Saves the file.</summary>
    public async ValueTask DownloadAsync(
        IStreamInfo streamInfo, string filePath, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        if (streamInfo is IAsked one)
            await _videos.SaveAsync(one.Ask, filePath, progress, cancellationToken).ConfigureAwait(false);
        else
            await _own.Videos.Streams.DownloadAsync(streamInfo, filePath, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The file's address, which works for an hour. This is what <c>streamInfo.Url</c> is in YoutubeExplode.</summary>
    public async ValueTask<string> GetUrlAsync(IStreamInfo streamInfo, CancellationToken cancellationToken = default) =>
        streamInfo is IAsked one ? (await _videos.FileAsync(one.Ask, cancellationToken).ConfigureAwait(false)).Url : streamInfo.Url;

    /// <summary>YoutubeExplode's own, asked from your own connection.</summary>
    public ValueTask<string> GetHttpLiveStreamUrlAsync(string videoId, CancellationToken cancellationToken = default) =>
        _own.Videos.Streams.GetHttpLiveStreamUrlAsync(videoId, cancellationToken);
}
