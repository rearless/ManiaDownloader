using Mania;
using System.IO;
using System.Net;
using System.Net.Http;

static class OnlinePreviewTests
{
    // 0.6 seconds of stereo silence encoded once from anullsrc. Tests need no external encoder.
    internal static byte[] Sample(string file)
    {
        using var input = typeof(OnlinePreviewTests).Assembly.GetManifestResourceStream(file)
            ?? throw new FileNotFoundException(file);
        var data = new byte[input.Length];
        input.ReadExactly(data);
        return data;
    }

    static HttpResponseMessage Audio(string file, string mime)
    {
        var body = new ByteArrayContent(Sample(file));
        body.Headers.ContentType = new(mime);
        return new() { Content = body };
    }

    sealed class Server(Func<CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method != HttpMethod.Get || request.RequestUri?.AbsoluteUri != "https://b.ppy.sh/preview/123.mp3" ||
                request.Headers.Authorization != null || request.Headers.Contains("Cookie"))
                throw new Exception("Unexpected preview request");
            return reply(ct);
        }
    }

    internal static async Task Core(Store store, Action<bool, string> check)
    {
        var map = new Chart { Set = 123, Id = 456, PreviewTime = 200 };
        var uri = SongPreview.OnlineUri(map)!;
        async Task<string> Prepare(HttpContent content)
        {
            using var client = new HttpClient(new Server(_ => Task.FromResult(new HttpResponseMessage { Content = content })));
            return await PreviewAudio.Online(uri, client, default);
        }
        static bool Wave(string path, int rate, int milliseconds)
        {
            byte[] bytes = File.ReadAllBytes(path);
            return bytes.AsSpan().StartsWith("RIFF"u8) && bytes.AsSpan(8).StartsWith("WAVE"u8) &&
                BitConverter.ToInt32(bytes, 24) == rate && BitConverter.ToInt32(bytes, 40) == bytes.Length - 44 &&
                Math.Abs((bytes.Length - 44) / 4d - rate * milliseconds / 1000d) < 2;
        }
        foreach (var (sample, rate) in new[] { ("silence-vorbis.ogg", 44100), ("silence-opus.ogg", 48000) })
        {
            var data = Sample(sample);
            string path = await Prepare(new ByteArrayContent(data));
            try { check(Wave(path, rate, 600), sample + " decodes into the complete stereo preview without padding"); }
            finally { ReplaySource.RemoveTemp(path); }

            string original = Path.Combine(store.Root, sample);
            File.WriteAllBytes(original, data);
            using (var local = await SongPreview.PrepareLocal(new ReplaySource(map, [], original), default))
            {
                path = local.Audio!;
                check(local.Temporary && local.Chart.PreviewTime == 0 && Wave(path, rate, 400),
                    sample + " local preview skips the requested 200 ms exactly once");
            }
            check(!File.Exists(path) && File.ReadAllBytes(original).SequenceEqual(data), "local Ogg cleanup preserves the original");
        }
        var mp3 = Sample("silence.mp3");
        string mp3Path = await Prepare(new ByteArrayContent(mp3));
        try { check(Path.GetExtension(mp3Path) == ".mp3" && File.ReadAllBytes(mp3Path).SequenceEqual(mp3), "MP3 preview stays intact"); }
        finally { ReplaySource.RemoveTemp(mp3Path); }

        async Task<bool> Rejected(HttpContent content, string reason)
        {
            try { ReplaySource.RemoveTemp(await Prepare(content)); return false; }
            catch (InvalidDataException e) { return e.Message.Contains(reason); }
        }
        check(await Rejected(new ByteArrayContent("OggS"u8.ToArray()), "OGG"), "truncated Ogg reports a decode error");
        var oversized = new ByteArrayContent(new byte[PreviewAudio.MaxBytes + 1]);
        oversized.Headers.ContentLength = null;
        check(await Rejected(oversized, "过大"), "preview byte limit applies with no declared length");
    }

    internal static async Task Run(Store store, Action<bool, string> check)
    {
        var map = new Chart { Set = 123, Id = 456 };
        var timeout = TimeSpan.FromSeconds(5);
        async Task<string?> Play(HttpResponseMessage response, Action? onStart = null)
        {
            using var http = new HttpClient(new Server(_ => Task.FromResult(response)));
            using var preview = new SongPreview(map, http);
            var finished = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool started = false;
            preview.Start(store.Root, () =>
            {
                started = preview.Playing;
                onStart?.Invoke();
            }, error => finished.TrySetResult(error));
            var message = await finished.Task.WaitAsync(timeout);
            if (started != (message == null)) throw new Exception("Unexpected preview state: " + message);
            return message;
        }

        check(await Play(Audio("silence-vorbis.ogg", "audio/mpeg")) == null,
            "online Vorbis starts and ends despite an MP3 address and MIME type");
        check(await Play(Audio("silence-opus.ogg", "audio/ogg")) == null,
            "online Ogg Opus starts and ends without a system Ogg decoder");

        // Deliver the previous response only after its replacement starts playing.
        var sent = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var delayed = new HttpClient(new Server(ct => { sent.SetResult(ct); return late.Task; }));
        bool staleCallback = false;
        CancellationToken pending;
        using (var previous = new SongPreview(map, delayed))
        {
            previous.Start(store.Root, () => staleCallback = true, _ => staleCallback = true);
            pending = await sent.Task.WaitAsync(timeout);
        }
        check(pending.IsCancellationRequested, "stopping a loading preview cancels its HTTP request");
        var next = await Play(Audio("silence.mp3", "audio/ogg"), () => late.SetResult(Audio("silence-vorbis.ogg", "audio/ogg")));
        check(next == null && !staleCallback, "MP3 plays with a misleading Ogg header and ignores the late response");

        var missing = await Play(new(HttpStatusCode.NotFound));
        var invalid = await Play(new() { Content = new StringContent("<html>not audio</html>") });
        check(missing?.Contains("暂无") == true && invalid?.Contains("格式") == true,
            "missing previews and invalid audio report distinct errors without starting playback");
        check((await Play(new(HttpStatusCode.TooManyRequests)))?.Contains("频繁") == true &&
            (await Play(new(HttpStatusCode.ServiceUnavailable)))?.Contains("503") == true,
            "rate limiting and HTTP failures give actionable messages");
    }
}
