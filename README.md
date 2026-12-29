# YouTube downloads in .NET, also on servers

The calls of [YoutubeExplode](https://github.com/Tyrrrz/YoutubeExplode) and its Converter, giving one MP4 with picture and sound, also
on servers and without FFmpeg.

[![NuGet](https://img.shields.io/nuget/v/Suprsonic.YoutubeDownloader)](https://www.nuget.org/packages/Suprsonic.YoutubeDownloader)

C# code that gets YouTube videos on your own computer often stops once it runs on Azure, AWS or in a container:

```
VideoUnplayableException: Video '...' is unplayable. Reason: 'Sign in to confirm you're not a bot'.
HttpRequestException: Response status code does not indicate success: 403 (Forbidden).
RequestLimitExceededException: Exceeded request rate limit.
```

Change one line, and the rest of your code stays as it is. The types are YoutubeExplode's own:

```diff
- using YoutubeExplode;
+ using Suprsonic.YoutubeDownloader;
```

```csharp
var youtube = new YoutubeClient();

var manifest = await youtube.Videos.Streams.GetManifestAsync("https://www.youtube.com/watch?v=aqz-KE-bpKQ");
var stream = manifest.GetMuxedStreams().GetWithHighestVideoQuality(); // 1080p, with its sound
await youtube.Videos.Streams.DownloadAsync(stream, "video.mp4");
```

Or in one call, as with YoutubeExplode.Converter (leave out `using YoutubeExplode.Converter;`):

```csharp
await youtube.Videos.DownloadAsync("https://www.youtube.com/watch?v=aqz-KE-bpKQ", "video.mp4"); // or "sound.mp3"
```

The file is fetched by [Suprsonic's video download API](https://suprsonic.ai/apis/video-download?utm_source=nuget&utm_medium=readme), so
it does not matter whether YouTube lets your server in. There are no cookies, no proxy and no FFmpeg to look after. It runs on .NET 8 and
newer, .NET Framework 4.6.1 and newer, and everything else with .NET Standard 2.0.

## Install

```bash
dotnet add package Suprsonic.YoutubeDownloader
```

A key comes with 25 free credits, enough for 8 videos, and needs no card:
[get a key](https://suprsonic.ai/get-api-key?utm_source=nuget&utm_medium=readme). It is read from the environment variable
`SUPRSONIC_API_KEY`, or given: `new YoutubeClient("omk_...")`.

## What works on a server

On 25 December 2026 we asked for eight public YouTube videos from eight of GitHub's cloud machines, with the lines of each package's
README. [The runs are public](https://github.com/founden-bot/youtube-downloader-dotnet/actions/workflows/measure.yml):

| Package | Videos that arrived, of 64 | What it said otherwise |
|---|---|---|
| `YoutubeExplode` 6.6.4 | 8, the same one on each machine | Sign in to confirm you're not a bot |
| `Suprsonic.YoutubeDownloader` | 64 | |

On a home connection YouTube is less strict, and YoutubeExplode is free: use it where it gets your videos. The two work together (below).

## In ASP.NET Core

```csharp
builder.Services.AddSingleton(new YoutubeClient(builder.Configuration["Suprsonic:ApiKey"]));
```

```csharp
app.MapGet("/video", async (string url, YoutubeClient youtube, CancellationToken stop) =>
{
    var file = await youtube.Videos.GetFileAsync(url, new() { Quality = "720" }, stop);
    return Results.Redirect(file.Url); // the visitor gets the file, your server never carries it
}).RequireAuthorization();
```

## What is different

- **One MP4 with picture and sound, up to 1080p**, where YouTube mostly has them apart. A video smaller than the size you choose comes at
  the size it has.
- **Choosing is free, the file is made when you ask for it.** The first bytes take about 5 to 30 seconds. An hour-long video can take a
  few minutes: it is waited for, or has its link sent to you (below).
- The files on offer are always the same: 720p, 1080p, 480p and 360p, and the sound as M4A. `DownloadAsync` also makes MP3. Their `Size`
  is 0 until the file is there; the opened stream knows its `Length`.
- Code that takes a picture and a sound apart keeps working: `Videos.DownloadAsync(streams, request)` makes them one file, charged once.
- A stream whose connection breaks goes on where it stopped, and it can be sought in.
- `o => o.SetQuality("720").SetPart(start, end)` gives a size, and that part of the video alone. `SetPreset` and `SetFFmpegPath` are
  accepted and not used.
- `Search`, `Videos.ClosedCaptions` and live streams are YoutubeExplode's own, asked from your own connection.
- Playlists and channels give up to 200 videos. Private videos are not in it.
- **More sites:** public TikTok, Instagram, Facebook, X and Vimeo links work in the same calls.

## The address of a file

`streamInfo.Url` is the one thing to write differently. Making the file costs credits, and a property is also read when a list is logged
or turned into JSON, so the address has a call of its own:

```csharp
var url = await youtube.Videos.Streams.GetUrlAsync(streamInfo); // works for an hour
```

`Videos.GetFileAsync(link)` gives it together with the file's name, title, length, size and cost.

## A long video, without waiting

```csharp
var job = await youtube.Videos.SendToAsync("https://your-app.com/hooks/video", link, new() { Quality = "1080" });
```

```csharp
app.MapPost("/hooks/video", async (HttpRequest request) =>
{
    var body = await new StreamReader(request.Body).ReadToEndAsync();
    var sent = VideoDelivery.Read(body, name => request.Headers[name], secret); // from youtube.GetWebhookSecretAsync(), once
    if (sent is null)
        return Results.Unauthorized();
    if (sent.File is { } file)
        queue.Add(sent.JobId, file.Url);
    return Results.Ok();
});
```

A server that does not answer is tried again for up to 18 hours.

## Free where YouTube lets you in

On a home connection YouTube is less strict, and YoutubeExplode is free: use it where it gets your videos. This has both in one call:

```csharp
var youtube = new YoutubeClient { OwnConnectionFirst = true };
```

YouTube is then asked from your own machine first, and what it gives there costs nothing: the sound, and a video in the height you ask for
when YouTube has it with its sound, which is mostly 360p. Everything else comes through Suprsonic.

## What it costs

| | |
|---|---|
| A video, whatever its length (up to 12 hours and 2 GB) | 3 credits |
| Its sound only, as M4A or MP3 | 2 credits |
| `Videos.GetAsync`: its title, channel, length and views | 1 credit |
| A playlist or a channel: up to 200 videos with their titles | 1 credit |
| The same file again within an hour | nothing |
| A video that does not arrive, or that your machine got by itself | nothing |

500 credits are $9 once, valid for 12 months: about 166 videos. Monthly plans bring a video to about $0.03
([prices](https://suprsonic.ai/plans?utm_source=nuget&utm_medium=readme)). `VideoFile.Credits` says what a file cost.

## When something goes wrong

Your `catch` blocks stay as they are: a video that is gone, private or for signed-in viewers is a `VideoUnavailableException`, and
everything is a `YoutubeExplodeException`. Each also says more:

```csharp
catch (Exception e) when (e is ISuprsonicError { Code: "insufficient_credits" or "video_private" } why)
{
    // why.PaymentUrl, why.IsRetriable
}
```

[All the codes](https://suprsonic.ai/apis/video-download?utm_source=nuget&utm_medium=readme#error-codes). Nothing is charged for an error.

## Good to know

- The video's address is sent to Suprsonic, with your key. Nothing else is.
- Download only what you have the right to. The sites' own terms apply to you.
- YoutubeExplode, whose types this uses, does not run on machines set up for Russia or Belarus.
- The package exists for [Python](https://github.com/founden-bot/pytube-suprsonic),
  [Node](https://github.com/founden-bot/ytdl-core-suprsonic), [PHP](https://github.com/founden-bot/youtube-downloader-php) and
  [Go](https://github.com/founden-bot/suprsonic-go) too, and there is
  [a plugin for yt-dlp](https://github.com/founden-bot/yt-dlp-suprsonic).
- Not affiliated with YoutubeExplode or YouTube. Made by [Suprsonic](https://suprsonic.ai/?utm_source=nuget&utm_medium=readme); questions
  to support@suprsonic.ai or the [issues](https://github.com/founden-bot/youtube-downloader-dotnet/issues).

MIT license.

## Live Browser Tools, Agent Skills & Hugging Face Spaces

Try Suprsonic capabilities directly in your browser (25 free credits on signup, no card; failed calls cost $0; keyless x402 & Stripe MPP available from `$0.01-$0.18/call`):

- **Video & Audio:** [TikTok Downloader](https://suprsonic.ai/tiktok-video-downloader), [Facebook Downloader](https://suprsonic.ai/facebook-video-downloader), [Video Clipper](https://suprsonic.ai/video-clipper), [SRT/VTT Subtitle Generator](https://suprsonic.ai/subtitle-generator), [Video to Frames](https://suprsonic.ai/video-to-frames), [Audio Transcriber](https://suprsonic.ai/audio-transcriber), [Ad Breakdown](https://suprsonic.ai/ad-breakdown)
- **Web Data & Enrichment:** [Email Verifier](https://suprsonic.ai/email-verifier), [Work Email Finder](https://suprsonic.ai/email-finder), [Phone Validator](https://suprsonic.ai/phone-validator), [Google Maps Scraper](https://suprsonic.ai/google-maps-scraper), [Company Enrichment](https://suprsonic.ai/company-enrichment), [Website Screenshot](https://suprsonic.ai/website-screenshot)
- **Document AI & Media:** [Invoice OCR Parser](https://suprsonic.ai/invoice-parser), [Background Remover](https://suprsonic.ai/background-remover), [File Converter](https://suprsonic.ai/file-converter), [JSON Extractor](https://suprsonic.ai/json-extractor)
- **Ecosystem:** [14 Agent Skills](https://github.com/founden-bot/suprsonic-skills) | [20 Live Hugging Face Spaces](https://huggingface.co/suprsonic) | [n8n Verified Node & 9 Blueprints](https://github.com/founden-bot/n8n-suprsonic-workflows)

## Try Live (Zero Login), Hosted Video MCP & Pricing

- **Zero-login browser playground:** [suprsonic.ai/playground](https://suprsonic.ai/playground?utm_source=github&utm_medium=youtube-downloader-dotnet)
- **Hosted Video MCP Server (Claude Code, Cursor, Codex, OpenAI Agents):** `https://suprsonic.ai/v1/mcp/video` (full 29-tool server: `https://suprsonic.ai/v1/mcp`)
- **9-Framework AI Agent Starter Cookbook:** [github.com/founden-bot/suprsonic-mcp-cookbook](https://github.com/founden-bot/suprsonic-mcp-cookbook)
- **Pricing ($0 on failed downloads):** 25 free credits on email confirmation (no card) at [suprsonic.ai/get-api-key](https://suprsonic.ai/get-api-key?utm_source=github&utm_medium=youtube-downloader-dotnet), prepaid packs (valid for 12 months) from [$9 Starter Pack (500 credits)](https://suprsonic.ai/get-api-key?buy_pack=starter_500&utm_source=github&utm_medium=youtube-downloader-dotnet), Pro $29/mo (7-day / 300-credit free trial) at [suprsonic.ai/plans](https://suprsonic.ai/plans), or [$290 Pro Annual Pass (24,000 credits)](https://suprsonic.ai/get-api-key?buy_pack=annual_pro_290&utm_source=github&utm_medium=youtube-downloader-dotnet).
