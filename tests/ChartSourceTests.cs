using Mania;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

static class ChartSourceTests
{
    sealed class Handler : HttpMessageHandler
    {
        public readonly List<string> Requests = [];
        public required Func<Uri, HttpResponseMessage> Reply;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            if (request.Headers.Authorization != null || request.Headers.Contains("Cookie") ||
                uri.Scheme != "https" || request.Method != HttpMethod.Get || uri.AbsolutePath.EndsWith(".osz"))
                throw new Exception("Unexpected request");
            Requests.Add(uri.AbsoluteUri);
            return Task.FromResult(Reply(uri));
        }
    }

    public static async Task Run(Store parent, Action<bool, string> check, Func<int, int, string, int, byte[]> fixture)
    {
        var store = new Store(Path.Combine(parent.Root, "chart-routes"));
        var legacy = JsonSerializer.Deserialize<Settings>("""{"SayoEnabled":true}""")!;
        check(legacy.ChartSource == ChartRoute.SayoOnly, "1.5 profiles keep SayoBot-only network consent");
        var settings = new Settings { Destination = Path.Combine(store.Root, "saved"), SayoEnabled = true,
            DataFolder = Path.Combine(store.Root, "game"), ChartSource = ChartRoute.OfficialFirst };
        var map = new Chart { Id = 101, Set = 25, Keys = 7 };
        var second = map with { Id = 102, Keys = 4 };
        Job Create(Settings config, bool both = false)
        {
            var job = new Job { Map = map };
            job.Include(both ? [map, second] : [map]);
            Transfer.Resolve(job, new(), config);
            return job;
        }
        byte[] Chart(int id, int keys = 7) => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(fixture(id, 25, "Stream", keys))
            .Replace("Mode:3", "Mode:3\nAudioFilename: test.wav"));
        HttpResponseMessage Text(byte[] data) => new() { Content = new ByteArrayContent(data) };
        HttpResponseMessage Metadata() => new() { Content = new StringContent("""
            {"status":0,"data":{"sid":25,"artist":"A","title":"B","creator":"C","bid_data":[
                {"bid":101,"mode":3,"CS":7,"version":"Seven"},{"bid":102,"mode":3,"CS":4,"version":"Four"}]}}
            """, Encoding.UTF8, "text/html") };
        const string first = "https://osu.ppy.sh/osu/101";
        const string info = "https://api.sayobot.cn/v2/beatmapinfo?0=25";
        var handler = new Handler { Reply = u => u.Host switch
        {
            "osu.ppy.sh" => Text(Chart(101, 4)),
            "api.sayobot.cn" => Metadata(),
            "dl.sayobot.cn" when u.AbsolutePath.Contains("Seven") => Text(Chart(101)),
            "dl.sayobot.cn" when u.AbsolutePath.Contains("Four") => Text(Chart(102, 4)),
            _ => throw new Exception("unexpected request " + u)
        } };
        using var http = new HttpClient(handler);
        ChartClient Client() => new(http, TimeSpan.Zero);
        var mixed = Create(settings, true);
        await SayoCharts.Download(mixed, settings, default, Client());
        var calls = handler.Requests;
        check(calls.Count == 5 && calls[0] == first && calls[1] == info && calls[3].EndsWith("/osu/102") &&
            calls.Count(u => u == info) == 1 && mixed.SheetCount == 2 && mixed.MissingAudio == "test.wav",
            "wrong keys or ID trigger fallback, share set metadata and validate each difficulty");
        check(File.ReadAllBytes(Path.Combine(mixed.SheetFolder, "101.osu")).SequenceEqual(Chart(101)) &&
            File.ReadAllBytes(Path.Combine(mixed.SheetFolder, "102.osu")).SequenceEqual(Chart(102, 4)),
            "only validated responses enter the shared cache");
        calls.Clear();
        await SayoCharts.Download(mixed, settings with { ChartSource = ChartRoute.SayoOnly }, default, Client());
        check(calls.Count == 0, "switching chart sources reuses verified cache offline");

        Settings Route(string folder, ChartRoute route) => settings with
            { Destination = Path.Combine(store.Root, folder), ChartSource = route };
        var reverse = Route("reverse", ChartRoute.SayoFirst);
        handler.Reply = u => u.Host == "api.sayobot.cn" ? new(HttpStatusCode.NotFound) : Text(Chart(u.AbsolutePath.EndsWith("101") ? 101 : 102, u.AbsolutePath.EndsWith("101") ? 7 : 4));
        await SayoCharts.Download(Create(reverse, true), reverse, default, Client());
        check(calls.SequenceEqual([info, first, "https://osu.ppy.sh/osu/102"]), "missing SayoBot metadata falls back to official IDs once per chart");

        var single = Route("only", ChartRoute.OfficialOnly);
        calls.Clear();
        handler.Reply = _ => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://invalid.example/test") } };
        var invalid = Create(single);
        try { await SayoCharts.Download(invalid, single, default, Client()); throw new Exception("redirect accepted"); }
        catch (InvalidDataException e)
        {
            check(calls.SequenceEqual([first]) && e.Message.Contains("302") && !Directory.EnumerateFiles(invalid.SheetFolder).Any(),
                "single source never redirects or contacts a fallback");
        }
        calls.Clear();
        handler.Reply = u => u.Host == "osu.ppy.sh" ? Text("PK not a chart"u8.ToArray()) : new(HttpStatusCode.NotFound);
        try { await SayoCharts.Download(invalid, single with { ChartSource = ChartRoute.OfficialFirst }, default, Client()); throw new Exception("invalid data accepted"); }
        catch (InvalidDataException e)
        {
            check(calls.SequenceEqual([first, info]) && e.Message.Contains("osu!") && e.Message.Contains("SayoBot") &&
                !Directory.EnumerateFiles(invalid.SheetFolder).Any(), "failed sources reported together without caching invalid bytes");
        }
        calls.Clear();
        using var stop = new CancellationTokenSource();
        handler.Reply = _ => { stop.Cancel(); return new(HttpStatusCode.NotFound); };
        try { await SayoCharts.Download(invalid, single with { ChartSource = ChartRoute.OfficialFirst }, stop.Token, Client()); throw new Exception("cancel ignored"); }
        catch (OperationCanceledException) { check(calls.SequenceEqual([first]), "cancel stops fallback immediately"); }
        calls.Clear();
        var limited = Route("limited", ChartRoute.OfficialFirst);
        handler.Reply = u => u.Host switch
        {
            "osu.ppy.sh" => new(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new(TimeSpan.FromMinutes(1)) } },
            "api.sayobot.cn" => Metadata(),
            _ => Text(u.AbsolutePath.Contains("Seven") ? Chart(101) : Chart(102, 4))
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        await SayoCharts.Download(Create(limited, true), limited, timeout.Token, Client());
        check(calls.Count == 4 && calls.Count(c => c.Contains("osu.ppy.sh")) == 1 && calls[1] == info,
            "Retry-After is isolated to one source and does not block the next difficulty");

        calls.Clear();
        var timeoutRoute = Route("timeout", ChartRoute.OfficialFirst);
        var cooling = Client();
        handler.Reply = u => u.Host switch
        {
            "osu.ppy.sh" => throw new TaskCanceledException("network timeout"),
            "api.sayobot.cn" => Metadata(),
            _ => Text(u.AbsolutePath.Contains("Seven") ? Chart(101) : Chart(102, 4))
        };
        await SayoCharts.Download(Create(timeoutRoute, true), timeoutRoute, timeout.Token, cooling);
        check(calls.Count == 4 && calls.Count(c => c == first) == 1,
            "timeout switches provider and avoids a second stall");
        using (var cancelling = new CancellationTokenSource(TimeSpan.FromMilliseconds(80)))
        {
            try { await cooling.WaitForSource(ChartRoute.OfficialOnly, cancelling.Token); throw new Exception("cooldown ignored"); }
            catch (OperationCanceledException) { check(cancelling.IsCancellationRequested, "single-source cooldown remains cancellable"); }
        }
        calls.Clear();
        handler.Reply = u => u.Host == "osu.ppy.sh" ? throw new HttpRequestException() : new(HttpStatusCode.NotFound);
        try { await SayoCharts.Download(invalid, single with { ChartSource = ChartRoute.OfficialFirst }, default, Client()); throw new Exception("both sources unavailable"); }
        catch (InvalidDataException) { check(calls.SequenceEqual([first, info]), "one unavailable source and one missing chart do not pause unrelated jobs"); }

        var inbox = Directory.CreateDirectory(Path.Combine(store.Root, "opp")).FullName;
        var local = Route("packages", ChartRoute.OfficialFirst) with { Inbox = inbox, SayoEnabled = false };
        var vm = new Session(store, _ => throw new Exception("unexpected launch")) { Config = local };
        await vm.Scan();
        var pending = Create(local, true);
        vm.Jobs.Add(pending);
        void ArchiveFile(string name, int? otherKeys)
        {
            var path = Path.Combine(inbox, name);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                using (var one = zip.CreateEntry("one.osu").Open()) one.Write(Chart(101));
                if (otherKeys.HasValue)
                {
                    using var two = zip.CreateEntry("two.osu").Open();
                    two.Write(Chart(102, otherKeys.Value));
                }
            }
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        }
        ArchiveFile("25 A - old.osz", null);
        ArchiveFile("25 A - wrong.osz", 7);
        ArchiveFile(".opp-25-example.part", 4);
        await vm.CheckArrivals();
        check(pending.State == "待获取", "OPP temporary files, stale sets and wrong key modes ignored");
        ArchiveFile("25 A - complete.osz", 4);
        vm.ReviewInbox();
        await vm.ConfigureSayo(true, "", ChartRoute.OfficialFirst);
        using var until = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (pending.State is "排队中" or "获取中") await Task.Delay(30, until.Token);
        check(pending.State == "已保存" && !pending.Sayo && pending.SheetCount == 0 &&
            File.ReadAllBytes(pending.Output).SequenceEqual(File.ReadAllBytes(Path.Combine(inbox, "25 A - complete.osz"))) &&
            !Directory.Exists(SayoCharts.Root(local)), "valid OPP archive takes priority before chart requests, preserving the original");
        check(store.LoadSettings().ChartSource == ChartRoute.OfficialFirst, "chart source choice persists");
        var paused = Create(local);
        paused.Sayo = true;
        paused.State = "已暂停";
        vm.Jobs.Add(paused);
        vm.ReviewInbox();
        await vm.CheckArrivals();
        check(paused.State == "已暂停", "automatic inbox matching leaves paused jobs untouched");
        vm.StopTransfers();
    }
}
