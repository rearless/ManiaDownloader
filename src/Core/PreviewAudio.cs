using System.Net;
using System.Net.Http;

namespace Mania;

internal static class PreviewAudio
{
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    internal const int MaxBytes = 4 * 1024 * 1024;
    static readonly HttpClient shared = new(new SocketsHttpHandler
    {
        UseCookies = false, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    });

    internal static TimeSpan Offset(int milliseconds, TimeSpan duration)
    {
        double length = duration.TotalMilliseconds;
        return TimeSpan.FromMilliseconds(milliseconds >= 0 && milliseconds < length ? milliseconds : length * .4);
    }

    internal static async Task<string> Online(Uri uri, HttpClient? client, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd(App.UserAgent);
        using var response = await (client ?? shared).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        switch (response.StatusCode)
        {
            case HttpStatusCode.OK: break;
            case HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.NoContent:
                throw new InvalidDataException("这张谱面暂无官网试听片段");
            case HttpStatusCode.TooManyRequests:
                throw new InvalidDataException("官网试听请求过于频繁，请稍后再试");
            default:
                throw new HttpRequestException($"HTTP {(int)response.StatusCode}", null, response.StatusCode);
        }

        // Bound the actual body too, including chunked responses without Content-Length.
        const string tooLarge = "官网试听片段过大，已停止加载";
        if (response.Content.Headers.ContentLength > MaxBytes) throw new InvalidDataException(tooLarge);
        try { await response.Content.LoadIntoBufferAsync(MaxBytes, token).ConfigureAwait(false); }
        catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            throw new InvalidDataException(tooLarge, e);
        }
        var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        // The official .mp3 URL and even Content-Type can disagree with the audio.
        if (bytes.AsSpan().StartsWith("OggS"u8))
        {
            using var stream = new MemoryStream(bytes, writable: false);
            return OggPreview.Decode(stream, 0, token);
        }
        if (!IsMp3(bytes)) throw new InvalidDataException("官网返回的试听片段损坏或格式不受支持");
        return Save(".mp3", output => output.Write(bytes), token);
    }

    static bool IsMp3(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 10 && data.StartsWith("ID3"u8))
        {
            int size = 0;
            foreach (byte b in data[6..10])
            {
                if (b > 127) return false;
                size = (size << 7) | b;
            }
            if (size > data.Length - 10) return false;
            data = data[(10 + size)..];
        }
        return data.Length >= 4 && data[0] == 0xff && (data[1] & 0xe6) == 0xe2 &&
            (data[1] & 0x18) != 8 && (data[2] & 0xf0) != 0xf0 && (data[2] & 0x0c) != 0x0c;
    }

    // WPF opens files by URI. Ownership passes to the single playback that requested the clip.
    internal static string Save(string extension, Action<Stream> write, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string path = ReplaySource.TempPath(extension);
        try
        {
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) write(output);
            token.ThrowIfCancellationRequested();
            return path;
        }
        catch { ReplaySource.RemoveTemp(path); throw; }
    }
}
