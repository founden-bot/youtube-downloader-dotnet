// What YoutubeExplode and this package bring home from this machine: eight public videos, the first 200 KB of each file.
// With the word "captions" behind it: the captions of eight public videos.
// Run by hand on cloud servers (.github/workflows/measure.yml). Without a Suprsonic key the last row is left out.
using YoutubeExplode.Videos.Streams;

var captions = args.Contains("captions");
string[] videos = captions
    ? ["jNQXAC9IVRw", "dQw4w9WgXcQ", "UF8uR6Z6KLc", "arj7oStGLkU", "2QlAMaARtwA", "D8iXZqJc1SU", "j3XQVArxLJY", "FPa4o9cjrUM"]
    : ["jNQXAC9IVRw", "aqz-KE-bpKQ", "dQw4w9WgXcQ", "k5Z7sFwFF7Q", "UF8uR6Z6KLc", "arj7oStGLkU", "YE7VzlLtp-4", "LXb3EKWsInQ"];

static async Task Begins(Stream stream, CancellationToken stop)
{
    var buffer = new byte[200_000];
    if (await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, stop) == 0)
        throw new InvalidDataException("an empty file");
}

// The lines of its README: the stream with picture and sound, or where a video has none, its picture and its sound apart,
// which its Converter package joins with FFmpeg.
static async Task YoutubeExplodes(string id, CancellationToken stop)
{
    using var youtube = new YoutubeExplode.YoutubeClient();
    var manifest = await youtube.Videos.Streams.GetManifestAsync(id, stop);
    IStreamInfo?[] streams = manifest.GetMuxedStreams().TryGetWithHighestVideoQuality() is { } whole
        ? [whole]
        : [manifest.GetVideoOnlyStreams().TryGetWithHighestVideoQuality(), manifest.GetAudioOnlyStreams().TryGetWithHighestBitrate()];
    foreach (var stream in streams)
    {
        await using var file = await youtube.Videos.Streams.GetAsync(stream ?? throw new InvalidDataException("no picture or no sound"), stop);
        await Begins(file, stop);
    }
}

static async Task Ours(string id, CancellationToken stop)
{
    using var youtube = new Suprsonic.YoutubeDownloader.YoutubeClient();
    var manifest = await youtube.Videos.Streams.GetManifestAsync(id, stop);
    await using var file = await youtube.Videos.Streams.GetAsync(manifest.GetMuxedStreams().First(), stop); // 720p
    await Begins(file, stop);
}

static async Task YoutubeExplodesCaptions(string id, CancellationToken stop)
{
    using var youtube = new YoutubeExplode.YoutubeClient();
    var manifest = await youtube.Videos.ClosedCaptions.GetManifestAsync(id, stop);
    if ((await youtube.Videos.ClosedCaptions.GetAsync(manifest.Tracks[0], stop)).Captions.Count == 0)
        throw new InvalidDataException("no lines");
}

static async Task OurCaptions(string id, CancellationToken stop)
{
    using var youtube = new Suprsonic.YoutubeDownloader.YoutubeClient();
    var manifest = await youtube.Videos.ClosedCaptions.GetManifestAsync(id, stop);
    if ((await youtube.Videos.ClosedCaptions.GetAsync(manifest.Tracks[0], stop)).Captions.Count == 0)
        throw new InvalidDataException("no lines");
}

static string Version(Type type) => type.Assembly.GetName().Version!.ToString(3);

var rows = new List<(string Name, Func<string, CancellationToken, Task> Get, bool Together)>
{
    ($"YoutubeExplode {Version(typeof(YoutubeExplode.YoutubeClient))}, " + (captions ? "captions" : "one file, or picture and sound apart"),
        captions ? YoutubeExplodesCaptions : YoutubeExplodes, false), // one after another, as gently as can be
};
if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SUPRSONIC_API_KEY")))
    rows.Add(($"Suprsonic.YoutubeDownloader {Version(typeof(Suprsonic.YoutubeDownloader.YoutubeClient))}, " + (captions ? "captions" : "one file with picture and sound"),
        captions ? OurCaptions : Ours, !captions));

var summary = "| Library | Arrived |\n|---|---|\n";
foreach (var (name, get, together) in rows)
{
    async Task<string?> Try(string id)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(together ? 3 : captions ? 2 : 1));
        try
        {
            await get(id, limit.Token);
            return null;
        }
        catch (Exception e)
        {
            var said = e.GetType().Name + ": " + string.Join(' ', e.Message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return said.Length > 220 ? said[..220] : said;
        }
    }

    var got = new List<string?>();
    if (together)
        got.AddRange(await Task.WhenAll(videos.Select(Try)));
    else
        foreach (var id in videos)
            got.Add(await Try(id));
    var line = $"| {name} | {got.Count(why => why is null)} of 8 |";
    Console.WriteLine(line + "\n    " + string.Join("\n    ", videos.Zip(got, (id, why) => $"{id}: {why ?? "arrived"}")));
    summary += line + "\n";
}
if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { } path)
    File.WriteAllText(path, summary);
