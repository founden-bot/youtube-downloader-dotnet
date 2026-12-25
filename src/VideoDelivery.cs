using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Suprsonic.YoutubeDownloader;

/// <summary>What your server gets when a download asked for with SendToAsync ends.</summary>
public sealed class VideoDelivery
{
    private VideoDelivery(string id, Told data) => (Id, JobId, Video) = (id, data.JobId, data.Url);

    /// <summary>The same at every try, so one that came twice is known.</summary>
    public string Id { get; }

    /// <summary>What SendToAsync answered.</summary>
    public string? JobId { get; }

    /// <summary>The link that was asked for.</summary>
    public string? Video { get; }

    /// <summary>The finished file, or null.</summary>
    public VideoFile? File { get; private set; }

    /// <summary>Why there is none, or null.</summary>
    public Exception? Error { get; private set; }

    /// <summary>
    /// Reads a delivery once its signature is right (https://www.standardwebhooks.com). Answer it with any 2xx status: until
    /// then it is sent again for up to 18 hours.
    /// </summary>
    /// <param name="body">The request's body, as it came.</param>
    /// <param name="header">Reads one of its headers: <c>name => request.Headers[name]</c>.</param>
    /// <param name="secret">What GetWebhookSecretAsync answered.</param>
    /// <returns>The delivery, or null when Suprsonic did not send it or it is older than five minutes.</returns>
    public static VideoDelivery? Read(string body, Func<string, string?> header, string secret)
    {
        string? id = header("webhook-id"), stamp = header("webhook-timestamp"), signatures = header("webhook-signature");
        if (id is null || signatures is null || !long.TryParse(stamp, NumberStyles.None, CultureInfo.InvariantCulture, out var at)
            || Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - at) > 300)
            return null;
        using var hmac = new HMACSHA256(Convert.FromBase64String(secret.StartsWith("whsec_", StringComparison.Ordinal) ? secret.Substring(6) : secret));
        var right = "v1," + Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{id}.{stamp}.{body}")));
        if (!signatures.Split(' ').Any(one => Same(one, right)))
            return null;

        using var json = JsonDocument.Parse(body);
        var said = json.RootElement;
        var data = new Told(said.Is("data"), (int)(said.Number("credits_used") ?? 0));
        var why = said.Is("error");
        return why is { ValueKind: JsonValueKind.Object }
            ? new VideoDelivery(id, data)
            {
                Error = new Refusal(0, why.Text("code"), why.Text("message") ?? "Suprsonic gave no reason", why.Text("payment_url"),
                    why.Is("is_retriable")?.ValueKind == JsonValueKind.True, 0).Exception(),
            }
            : new VideoDelivery(id, data) { File = data.File() };
    }

    /// <summary>Compares in the same time wherever they differ.</summary>
    private static bool Same(string one, string other)
    {
        var differs = one.Length ^ other.Length;
        for (var i = 0; i < one.Length && i < other.Length; i++)
            differs |= one[i] ^ other[i];
        return differs == 0;
    }
}
