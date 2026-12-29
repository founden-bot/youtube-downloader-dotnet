using YoutubeExplode.Exceptions;

namespace Suprsonic.YoutubeDownloader;

/// <summary>What Suprsonic says when it cannot do something. Nothing is charged for it.</summary>
public interface ISuprsonicError
{
    /// <summary>A word your code can read, such as video_private: https://suprsonic.ai/apis/video-download#error-codes</summary>
    string? Code { get; }

    /// <summary>The HTTP status, or 0 when there was none.</summary>
    int Status { get; }

    /// <summary>Where to buy more, when that is what is missing.</summary>
    string? PaymentUrl { get; }

    /// <summary>Whether asking again can help.</summary>
    bool IsRetriable { get; }
}

/// <summary>Something is wrong with the question, the key or the credits.</summary>
public class SuprsonicException : YoutubeExplodeException, ISuprsonicError
{
    internal SuprsonicException(string message, Refusal? why = null) : base(message) =>
        (Code, Status, PaymentUrl, IsRetriable) = (why?.Code, why?.Status ?? 0, why?.PaymentUrl, why?.IsRetriable ?? false);

    private SuprsonicException(string message, SuprsonicException same) : base(message) =>
        (Code, Status, PaymentUrl, IsRetriable) = (same.Code, same.Status, same.PaymentUrl, same.IsRetriable);

    /// <summary>The same, after what YouTube said first.</summary>
    internal SuprsonicException After(string first) => new(first + Message, this);

    /// <inheritdoc />
    public string? Code { get; }

    /// <inheritdoc />
    public int Status { get; }

    /// <inheritdoc />
    public string? PaymentUrl { get; }

    /// <inheritdoc />
    public bool IsRetriable { get; }
}

/// <summary>
/// This video cannot be had: it is gone, private, or for signed-in viewers. It is caught as YoutubeExplode's
/// <see cref="VideoUnavailableException" /> and <see cref="VideoUnplayableException" /> are.
/// </summary>
public class VideoNotAvailableException : VideoUnavailableException, ISuprsonicError
{
    internal VideoNotAvailableException(string message, Refusal why) : base(message) =>
        (Code, Status, PaymentUrl, IsRetriable) = (why.Code, why.Status, why.PaymentUrl, why.IsRetriable);

    /// <inheritdoc />
    public string? Code { get; }

    /// <inheritdoc />
    public int Status { get; }

    /// <inheritdoc />
    public string? PaymentUrl { get; }

    /// <inheritdoc />
    public bool IsRetriable { get; }
}

internal sealed record Refusal(int Status, string? Code, string Message, string? PaymentUrl, bool IsRetriable, double RetryAfter)
{
    public Exception Exception()
    {
        var said = PaymentUrl is not null && !Message.Contains(PaymentUrl) ? Message + " " + PaymentUrl : Message;
        return Code switch
        {
            "video_not_found" or "video_private" or "video_not_shown" or "sign_in_required" or "age_restricted" or "members_only" or "paid_video"
                or "password_protected" or "embed_only" or "region_blocked" or "drm_protected" or "not_ready" or "no_video"
                => new VideoNotAvailableException(said, this),
            _ => new SuprsonicException(said, this),
        };
    }
}
