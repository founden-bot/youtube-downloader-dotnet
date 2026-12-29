using System.Globalization;
using YoutubeExplode.Common;
using YoutubeExplode.Videos;
using YoutubeExplode.Videos.ClosedCaptions;

namespace Suprsonic.YoutubeDownloader;

/// <summary>
/// A video's captions, with the calls of YoutubeExplode. YouTube is asked from your own connection first, and what it gives
/// there is free. What it refuses comes through Suprsonic: 1 credit for the languages with the captions in the one spoken,
/// and 1 for each other language you read.
/// </summary>
public class ClosedCaptionClient
{
    private readonly Api _api;
    private readonly global::YoutubeExplode.Videos.ClosedCaptions.ClosedCaptionClient _own;

    internal ClosedCaptionClient(Api api, global::YoutubeExplode.YoutubeClient own) => (_api, _own) = (api, own.Videos.ClosedCaptions);

    /// <summary>The languages a video has captions in, by its link or its YouTube id. It is empty for a video without any.</summary>
    public async ValueTask<ClosedCaptionManifest> GetManifestAsync(string videoId, CancellationToken cancellationToken = default)
    {
        var refused = _api.Shut;
        if (refused is null && VideoId.TryParse(videoId) is { } id)
        {
            try
            {
                return await _own.GetManifestAsync(id, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                refused = e; // whatever YouTube says to this machine is only a reason to go on
                _api.Refused(e);
            }
        }
        var link = VideoClient.Link(videoId);
        var said = await AskAsync(link, "original", refused, cancellationToken).ConfigureAwait(false);
        var tracks = new List<ClosedCaptionTrackInfo>();
        if (said.Captions is { } spoken)
            tracks.Add(new Track(link, spoken.Language, spoken.Automatic) { Read = spoken });
        foreach (var language in said.CaptionLanguages)
        {
            if (!tracks.Cast<Track>().Any(one => one.Asked == language || one.Language.Code == Track.Code(language)))
                tracks.Add(new Track(link, language, false));
        }
        return new ClosedCaptionManifest(tracks);
    }

    /// <summary>The captions themselves: every line with its text, its start and how long it stands. Reading a track twice is charged once.</summary>
    public async ValueTask<ClosedCaptionTrack> GetAsync(ClosedCaptionTrackInfo trackInfo, CancellationToken cancellationToken = default)
    {
        if (trackInfo is Track known)
        {
            known.Read ??= await ReadAsync(known.Link, known.Asked, null, cancellationToken).ConfigureAwait(false);
            return known.Read.Track();
        }
        Exception? refused = null;
        try
        {
            var track = await _own.GetAsync(trackInfo, cancellationToken).ConfigureAwait(false);
            if (track.Captions.Count > 0)
                return track; // YouTube also answers a server it does not trust with an empty file
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            refused = e;
        }
        var video = trackInfo.Url.Split('?', '&').FirstOrDefault(part => part.StartsWith("v=", StringComparison.Ordinal))?.Substring(2);
        return (await ReadAsync(VideoClient.Link(video ?? trackInfo.Url), trackInfo.Language.Code, refused, cancellationToken).ConfigureAwait(false)).Track();
    }

    /// <summary>Writes the captions as SRT.</summary>
    public async ValueTask WriteToAsync(
        ClosedCaptionTrackInfo trackInfo, TextWriter writer, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        static string At(TimeSpan time) =>
            ((int)time.TotalHours).ToString("00", CultureInfo.InvariantCulture) + time.ToString(@"\:mm\:ss\,fff", CultureInfo.InvariantCulture);

        var lines = (await GetAsync(trackInfo, cancellationToken).ConfigureAwait(false)).Captions;
        for (var i = 0; i < lines.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = lines[i];
            // An arrow inside a line would be read as a time.
            await writer.WriteLineAsync(string.Join(Environment.NewLine, (i + 1).ToString(CultureInfo.InvariantCulture),
                At(line.Offset) + " --> " + At(line.Offset + line.Duration), line.Text.Replace("-->", "->"), "")).ConfigureAwait(false);
            progress?.Report((i + 1.0) / lines.Count);
        }
    }

    /// <summary>Saves the captions as an SRT file.</summary>
    public async ValueTask DownloadAsync(
        ClosedCaptionTrackInfo trackInfo, string filePath, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        await WriteToAsync(trackInfo, text, progress, cancellationToken).ConfigureAwait(false);
        File.WriteAllText(filePath, text.ToString()); // only once it is whole
    }

    private async Task<Spoken> ReadAsync(string link, string language, Exception? refused, CancellationToken cancellationToken) =>
        (await AskAsync(link, language, refused, cancellationToken).ConfigureAwait(false)).Captions
            ?? throw new SuprsonicException($"This video has no captions in \"{language}\": {link}");

    private async Task<Told> AskAsync(string link, string language, Exception? refused, CancellationToken cancellationToken)
    {
        try
        {
            return await _api.AskAsync("video/info", Api.Write(json =>
            {
                json.WriteString("url", link);
                json.WriteString("captions", language.Contains("_") ? Track.Code(language) : language);
                json.WriteBoolean("caption_times", true);
            }), cancellationToken).ConfigureAwait(false);
        }
        catch (SuprsonicException e) when (refused is not null)
        {
            throw e.After("YouTube refused this machine (" + refused.Message.Trim().TrimEnd('.') + "). ");
        }
    }

    /// <summary>A language that is read through Suprsonic, and its lines once they were.</summary>
    private sealed class Track(string link, string language, bool automatic)
        : ClosedCaptionTrackInfo(link, new Language(Code(language), Name(Code(language), automatic)), automatic)
    {
        public string Link => Url;

        public string Asked => language;

        public Spoken? Read { get; set; }

        /// <summary>The language of a track that also has a name: "en-eEY6OEpapPo" is one of the "en" captions.</summary>
        public static string Code(string language)
        {
            var cut = language.Length - 12;
            return cut >= 2 && language[cut] == '-' && language.Substring(cut + 1).All(c => char.IsLetterOrDigit(c) || c is '-' or '_')
                && language.IndexOf('-') is var first && (first == cut || language.Substring(0, cut).Split('-').All(part => part.Length is >= 2 and <= 8))
                    ? language.Substring(0, cut) : language;
        }

        private static string Name(string code, bool automatic)
        {
            var name = code;
            try
            {
                name = CultureInfo.GetCultureInfo(code).EnglishName;
            }
            catch (CultureNotFoundException)
            {
                // A machine without language data: the code says it too.
            }
            return automatic ? name + " (auto-generated)" : name;
        }
    }
}

/// <summary>The captions of a video in one language.</summary>
internal sealed record Spoken(string Language, bool Automatic, IReadOnlyList<ClosedCaption> Lines)
{
    public ClosedCaptionTrack Track() => new(Lines);
}
