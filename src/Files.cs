using System.Globalization;
using YoutubeExplode.Common;
using YoutubeExplode.Videos.Streams;

namespace Suprsonic.YoutubeDownloader;

/// <summary>Which file of a video you want. As it is: a 1080p MP4, or the size the video has when that is smaller.</summary>
public sealed class DownloadOptions
{
    /// <summary>"360", "480", "720", "1080" or "best". A smaller video comes at the size it has.</summary>
    public string Quality { get; set; } = "1080";

    /// <summary>"mp4", or "mp3" or "m4a" for the sound alone.</summary>
    public string Format { get; set; } = "mp4";

    /// <summary>With <see cref="End" />: only that part of the video, up to three minutes.</summary>
    public TimeSpan? Start { get; set; }

    /// <summary>Where the part ends.</summary>
    public TimeSpan? End { get; set; }
}

/// <summary>A finished file.</summary>
public sealed class VideoFile
{
    /// <summary>Where the file is, until <see cref="ExpiresAt" />.</summary>
    public string Url { get; internal set; } = "";

    /// <summary>When the address stops working. The file itself is kept for a day.</summary>
    public DateTimeOffset? ExpiresAt { get; internal set; }

    /// <summary>The video's title as a file name.</summary>
    public string? Name { get; internal set; }

    /// <summary>The video's title.</summary>
    public string? Title { get; internal set; }

    /// <summary>How long it plays.</summary>
    public TimeSpan? Duration { get; internal set; }

    /// <summary>The height it came in, such as "1080p".</summary>
    public string? Quality { get; internal set; }

    /// <summary>What it cost: 0 when the same file was asked for within the hour, or when your own connection got it.</summary>
    public int Credits { get; internal set; }

    /// <summary>Where it was saved, after a download.</summary>
    public string? Path { get; internal set; }
}

/// <summary>YoutubeExplode.Converter's presets. They are accepted and not used: nothing is converted on your machine.</summary>
public enum ConversionPreset
{
#pragma warning disable CS1591
    VerySlow = -2,
    Slow = -1,
    Medium = 0,
    Fast = 1,
    VeryFast = 2,
    UltraFast = 3,
#pragma warning restore CS1591
}

/// <summary>A file to save, as <see cref="ConversionRequestBuilder" /> makes it.</summary>
public sealed class ConversionRequest
{
    internal ConversionRequest(string outputFilePath, DownloadOptions options) => (OutputFilePath, Options) = (outputFilePath, options);

    /// <summary>Where the file goes.</summary>
    public string OutputFilePath { get; }

    /// <summary>Which file it is.</summary>
    public DownloadOptions Options { get; }
}

/// <summary>The choices of a download, with the calls of YoutubeExplode.Converter.</summary>
public sealed class ConversionRequestBuilder(string outputFilePath)
{
    private readonly DownloadOptions _options = new();
    private string? _format;

    /// <summary>"mp4", "mp3" or "m4a". Read from the file's name where it is not set.</summary>
    public ConversionRequestBuilder SetContainer(string container)
    {
        _format = container.TrimStart('.').ToLowerInvariant();
        return this;
    }

    /// <summary>The same with YoutubeExplode's <see cref="Container" />.</summary>
    public ConversionRequestBuilder SetContainer(Container container) => SetContainer(container.Name);

    /// <summary>The same under its older name.</summary>
    public ConversionRequestBuilder SetFormat(string format) => SetContainer(format);

    /// <summary>"360", "480", "720", "1080" or "best".</summary>
    public ConversionRequestBuilder SetQuality(string quality)
    {
        _options.Quality = quality.TrimEnd('p');
        return this;
    }

    /// <summary>Only this part of the video, up to three minutes.</summary>
    public ConversionRequestBuilder SetPart(TimeSpan start, TimeSpan end)
    {
        (_options.Start, _options.End) = (start, end);
        return this;
    }

    /// <summary>Accepted and not used: nothing is converted on your machine.</summary>
    public ConversionRequestBuilder SetPreset(ConversionPreset preset) => this;

    /// <summary>Accepted and not used: there is no FFmpeg to find.</summary>
    public ConversionRequestBuilder SetFFmpegPath(string path) => this;

    /// <summary>Accepted and not used: there is no FFmpeg to start.</summary>
    public ConversionRequestBuilder SetEnvironmentVariable(string name, string? value) => this;

    /// <summary>The finished choices.</summary>
    public ConversionRequest Build()
    {
        var format = _format ?? Path.GetExtension(outputFilePath).TrimStart('.').ToLowerInvariant();
        _options.Format = format switch
        {
            "" => "mp4",
            "mp4" or "mp3" or "m4a" => format,
            _ => throw new ArgumentException($"Files come as mp4, mp3 or m4a, not as {format}."),
        };
        return new ConversionRequest(outputFilePath, _options);
    }
}

/// <summary>One file of one video.</summary>
internal sealed class Ask(string link, DownloadOptions? options = null)
{
    public string Link { get; } = link;

    public DownloadOptions Options { get; } = options ?? new DownloadOptions();

    public byte[] Json(string? webhookUrl = null) => Api.Write(json =>
    {
        json.WriteString("url", Link);
        json.WriteString("quality", Options.Quality);
        json.WriteString("format", Options.Format);
        if (Options.Start is not null || Options.End is not null)
        {
            json.WriteNumber("start_seconds", Options.Start?.TotalSeconds ?? 0);
            if (Options.End is { } end)
                json.WriteNumber("end_seconds", end.TotalSeconds);
        }
        if (webhookUrl is not null)
            json.WriteString("webhook_url", webhookUrl);
    });
}

internal interface IAsked
{
    Ask Ask { get; }
}

/// <summary>
/// The files every video is offered as, in YoutubeExplode's own types. The address is made only when it is asked for with
/// GetUrlAsync: a property that started a paid download would run whenever a manifest is logged or serialized.
/// </summary>
internal static class Offered
{
    private const string Address = "https://github.com/founden-bot/youtube-downloader-dotnet#the-address-of-a-file";
    private const string Aac = "mp4a.40.2", H264 = "avc1.640028";

    private static readonly (int Width, int Height, long Bitrate)[] Sizes =
        [(1280, 720, 2_500_000), (1920, 1080, 4_500_000), (854, 480, 1_200_000), (640, 360, 700_000)];

    public static IReadOnlyList<IStreamInfo> For(string link) =>
    [
        .. Sizes.Select(size => new Whole(link, size.Width, size.Height, size.Bitrate)),
        new Sound(link),
        .. Sizes.Select(size => new Picture(link, size.Width, size.Height, size.Bitrate)),
    ];

    private static NotSupportedException AskForIt() =>
        new("Ask for a file's address with: await youtube.Videos.Streams.GetUrlAsync(streamInfo)");

    private static Ask Video(string link, int height) =>
        new(link, new DownloadOptions { Quality = height.ToString(CultureInfo.InvariantCulture) });

    private sealed class Whole(string link, int width, int height, long bitrate)
        : MuxedStreamInfo(Address, Container.Mp4, default, new Bitrate(bitrate), Aac, null, null, H264,
            new VideoQuality(height, 30), new Resolution(width, height), false), IStreamInfo, IAsked
    {
        string IStreamInfo.Url => throw AskForIt();
        public Ask Ask { get; } = Video(link, height);
    }

    /// <summary>For code that takes picture and sound apart. The file it gives has the sound in it already.</summary>
    private sealed class Picture(string link, int width, int height, long bitrate)
        : VideoOnlyStreamInfo(Address, Container.Mp4, default, new Bitrate(bitrate), H264,
            new VideoQuality(height, 30), new Resolution(width, height), false), IStreamInfo, IAsked
    {
        string IStreamInfo.Url => throw AskForIt();
        public Ask Ask { get; } = Video(link, height);
    }

    private sealed class Sound(string link)
        : AudioOnlyStreamInfo(Address, Container.Mp4, default, new Bitrate(128_000), Aac, null, null), IStreamInfo, IAsked
    {
        string IStreamInfo.Url => throw AskForIt();
        public Ask Ask { get; } = new(link, new DownloadOptions { Format = "m4a" });
    }
}
