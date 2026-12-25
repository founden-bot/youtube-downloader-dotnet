using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace Suprsonic.YoutubeDownloader;

/// <summary>A finished file, read to its end: a connection that breaks is taken up again where it stopped.</summary>
internal sealed class FileStreamOnline : Stream
{
    private const int MostBreaks = 5;
    private readonly HttpClient _http;
    private readonly string _link;
    private readonly TimeSpan _pause;
    private HttpResponseMessage? _response;
    private Stream? _body;
    private long _at, _size = -1;
    private int _breaks;

    private FileStreamOnline(HttpClient http, string link, TimeSpan pause) => (_http, _link, _pause) = (http, link, pause);

    public static async Task<Stream> OpenAsync(HttpClient http, string link, TimeSpan pause, CancellationToken cancellationToken)
    {
        var stream = new FileStreamOnline(http, link, pause);
        await stream.ConnectAsync(cancellationToken).ConfigureAwait(false);
        return stream;
    }

    public override bool CanRead => true;
    public override bool CanSeek => _size >= 0;
    public override bool CanWrite => false;
    public override long Length => _size;

    public override long Position
    {
        get => _at;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        if (!CanSeek)
            throw new NotSupportedException();
        var to = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _at + offset, _ => _size + offset };
        if (to < 0)
            throw new IOException("There is nothing before the beginning of a file.");
        if (to != _at)
            Drop();
        return _at = to;
    }

    private async Task ConnectAsync(CancellationToken cancellationToken)
    {
        while (_body is null)
        {
            try
            {
                using var ask = new HttpRequestMessage(HttpMethod.Get, _link);
                if (_at > 0)
                    ask.Headers.Range = new RangeHeaderValue(_at, null);
                _response = await _http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if (_response.StatusCode != (_at > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK))
                    throw new HttpRequestException($"The file answered with HTTP {(int)_response.StatusCode}.");
                if (_size < 0)
                    _size = _response.Content.Headers.ContentLength ?? -1;
                _body = await _response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            }
            catch (Exception e) when (Broken(e, cancellationToken))
            {
                await AgainAsync(e, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static bool Broken(Exception e, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested && e is HttpRequestException or IOException or OperationCanceledException;

    private Task AgainAsync(Exception? why, CancellationToken cancellationToken)
    {
        Drop();
        if (++_breaks > MostBreaks)
            throw new IOException("The file could not be read to its end. Asked for again within an hour, it is free.", why);
        return Task.Delay(TimeSpan.FromTicks(_pause.Ticks * _breaks / 2), cancellationToken);
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        while (count > 0 && (_size < 0 || _at < _size))
        {
            await ConnectAsync(cancellationToken).ConfigureAwait(false);
            Exception? why = null;
            try
            {
                var n = await _body!.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
                if (n > 0)
                {
                    (_at, _breaks) = (_at + n, 0);
                    return n;
                }
                if (_size < 0)
                    return 0; // nobody said how long it is, so its end is where it ends
            }
            catch (Exception e) when (Broken(e, cancellationToken))
            {
                why = e;
            }
            await AgainAsync(why, cancellationToken).ConfigureAwait(false);
        }
        return 0;
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        Task.Run(() => ReadAsync(buffer, offset, count, CancellationToken.None)).GetAwaiter().GetResult();

#if NET8_0_OR_GREATER
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(buffer, out ArraySegment<byte> whole))
            return await ReadAsync(whole.Array!, whole.Offset, whole.Count, cancellationToken).ConfigureAwait(false);
        var part = new byte[Math.Min(buffer.Length, 81920)];
        var n = await ReadAsync(part, 0, part.Length, cancellationToken).ConfigureAwait(false);
        part.AsMemory(0, n).CopyTo(buffer);
        return n;
    }
#endif

    private void Drop()
    {
        _body?.Dispose();
        _response?.Dispose();
        (_body, _response) = (null, null);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            Drop();
        base.Dispose(disposing);
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
