using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using YoutubeExplode.Channels;
using YoutubeExplode.Common;
using YoutubeExplode.Playlists;
using YoutubeExplode.Search;
using YoutubeExplode.Videos;

namespace Suprsonic.YoutubeDownloader;

/// <summary>
/// Downloads YouTube videos from any server, with the calls of YoutubeExplode and its own types.
/// </summary>
/// <remarks>
/// The file is fetched by Suprsonic's API (https://suprsonic.ai/apis/video-download), which charges only for a file that
/// arrives. One client serves your whole application.
/// </remarks>
public class YoutubeClient : IDisposable
{
    private readonly global::YoutubeExplode.YoutubeClient _own;

    /// <summary>A client whose key is read from the environment variable SUPRSONIC_API_KEY.</summary>
    public YoutubeClient() : this((string?)null) { }

    /// <summary>A client with this key.</summary>
    /// <param name="apiKey">Your key. SUPRSONIC_API_KEY is read where it is null or empty.</param>
    /// <param name="http">What every request goes through, or null for one of its own.</param>
    public YoutubeClient(string? apiKey, HttpClient? http = null) : this(apiKey, http, []) { }

    /// <summary>A client that sends through this <see cref="HttpClient" />, with the key in SUPRSONIC_API_KEY.</summary>
    public YoutubeClient(HttpClient http) : this(null, http, []) { }

    /// <summary>YoutubeExplode's own. The cookies are used only for what is asked from your own connection.</summary>
    public YoutubeClient(IReadOnlyList<Cookie> initialCookies) : this(null, null, initialCookies) { }

    /// <summary>YoutubeExplode's own. The cookies are used only for what is asked from your own connection.</summary>
    public YoutubeClient(HttpClient http, IReadOnlyList<Cookie> initialCookies) : this(null, http, initialCookies) { }

    internal YoutubeClient(string? apiKey, HttpClient? http, IReadOnlyList<Cookie> cookies, string address = Api.Home)
    {
        _own = http is null ? new(cookies) : new(http, cookies);
        var api = new Api(apiKey, http, address);
        Videos = new VideoClient(api, this, _own);
        Playlists = new PlaylistClient(api);
        Channels = new ChannelClient(api);
    }

    /// <summary>Videos: their details and their files.</summary>
    public VideoClient Videos { get; }

    /// <summary>Playlists, up to their first 200 videos.</summary>
    public PlaylistClient Playlists { get; }

    /// <summary>Channels, up to their newest 200 videos.</summary>
    public ChannelClient Channels { get; }

    /// <summary>YoutubeExplode's own search, asked from your own connection.</summary>
    public SearchClient Search => _own.Search;

    /// <summary>
    /// Asks YouTube from your own connection first, and what it gives there is free. It is used for the sound, and for a
    /// video when YouTube has the height you ask for with picture and sound together, which is mostly 360p. Off by default.
    /// </summary>
    public bool OwnConnectionFirst { get; set; }

    /// <summary>The secret <see cref="VideoDelivery.Read" /> checks a delivery with. It stays the same for your account.</summary>
    public async ValueTask<string> GetWebhookSecretAsync(CancellationToken cancellationToken = default) =>
        (await Videos.Api.AskAsync("webhooks/secret", null, cancellationToken).ConfigureAwait(false)).Secret ?? "";

    /// <inheritdoc />
    public void Dispose()
    {
        _own.Dispose();
        GC.SuppressFinalize(this);
    }
}

/// <summary>Playlists, with the calls of YoutubeExplode. Reading one costs 1 credit.</summary>
public class PlaylistClient
{
    private readonly Api _api;

    internal PlaylistClient(Api api) => _api = api;

    /// <summary>What is known of a playlist, by its link or its id.</summary>
    public async ValueTask<Playlist> GetAsync(string playlistId, CancellationToken cancellationToken = default)
    {
        var said = await _api.ListAsync(Link(playlistId), cancellationToken).ConfigureAwait(false);
        return new Playlist(new PlaylistId(Id(playlistId)), said.Title ?? "", said.Author, "", said.Videos.Count, said.Thumbnails);
    }

    /// <summary>The videos of a playlist, a channel or a TikTok account, up to its first 200.</summary>
    public async IAsyncEnumerable<PlaylistVideo> GetVideosAsync(
        string playlistId, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var said = await _api.ListAsync(Link(playlistId), cancellationToken).ConfigureAwait(false);
        foreach (var video in said.Entries(new PlaylistId(Id(playlistId))))
            yield return video;
    }

    /// <summary>The same videos, all in one batch.</summary>
    public async IAsyncEnumerable<Batch<PlaylistVideo>> GetVideoBatchesAsync(
        string playlistId, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var said = await _api.ListAsync(Link(playlistId), cancellationToken).ConfigureAwait(false);
        yield return new Batch<PlaylistVideo>(said.Entries(new PlaylistId(Id(playlistId))));
    }

    private static string Id(string playlist) => PlaylistId.TryParse(playlist)?.Value ?? playlist;

    private static string Link(string playlist) =>
        PlaylistId.TryParse(playlist) is { } id ? "https://www.youtube.com/playlist?list=" + id.Value : playlist;
}

/// <summary>Channels, with the calls of YoutubeExplode. Reading one costs 1 credit.</summary>
public class ChannelClient
{
    private readonly Api _api;

    internal ChannelClient(Api api) => _api = api;

    /// <summary>What is known of a channel, by its link or its id.</summary>
    public async ValueTask<Channel> GetAsync(string channelId, CancellationToken cancellationToken = default)
    {
        var said = await _api.ListAsync(Link(channelId), cancellationToken).ConfigureAwait(false);
        return new Channel(new ChannelId(said.ChannelId ?? channelId), said.Uploader ?? said.Title ?? "", said.Thumbnails);
    }

    /// <summary>The same by its handle: a link with @name, or the name alone.</summary>
    public ValueTask<Channel> GetByHandleAsync(string channelHandle, CancellationToken cancellationToken = default) =>
        GetAsync(Named(channelHandle, "@"), cancellationToken);

    /// <summary>The same by its user name: a link with /user/name, or the name alone.</summary>
    public ValueTask<Channel> GetByUserAsync(string userName, CancellationToken cancellationToken = default) =>
        GetAsync(Named(userName, "user/"), cancellationToken);

    /// <summary>The same by its custom address: a link with /c/name, or the name alone.</summary>
    public ValueTask<Channel> GetBySlugAsync(string channelSlug, CancellationToken cancellationToken = default) =>
        GetAsync(Named(channelSlug, "c/"), cancellationToken);

    /// <summary>The videos of a channel, the newest first, up to 200.</summary>
    public async IAsyncEnumerable<PlaylistVideo> GetUploadsAsync(
        string channelId, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var said = await _api.ListAsync(Link(channelId), cancellationToken).ConfigureAwait(false);
        foreach (var video in said.Entries(new PlaylistId(channelId)))
            yield return video;
    }

    private static string Link(string channel) =>
        ChannelId.TryParse(channel) is { } id ? "https://www.youtube.com/channel/" + id.Value : channel;

    private static string Named(string name, string kind) =>
        name.Contains("/") ? name : "https://www.youtube.com/" + kind + name.TrimStart('@');
}
