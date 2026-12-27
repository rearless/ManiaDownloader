using Mania;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

static class PpTests
{
    internal sealed class Server : HttpMessageHandler
    {
        public int Logins, Searches, Syncs;
        public string Name = "", Query = "", Uid = "";
        public bool Hold, Cancelled;
        public string? Response;
        public string SyncResponse = """{"success":true,"data":null}""";
        public double? NewPp;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!;
            if (url.Scheme != "https" || url.Host != "alphaosu.keytoix.vip" ||
                request.Headers.Authorization != null || request.Headers.Contains("Cookie"))
                throw new Exception("unexpected AlphaOSU host or credentials");
            static HttpResponseMessage Reply(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };
            if (url.AbsolutePath == "/api/v1/login" && request.Method == HttpMethod.Post)
            {
                Logins++;
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                Name = body.RootElement.GetProperty("username").GetString()!;
                if (body.RootElement.EnumerateObject().Count() != 1 || request.Headers.Contains("uid"))
                    throw new Exception("unexpected data in player lookup");
                if (Name == "Second") return Reply("""{"success":true,"data":{"uid":"54321"}}""");
                return Reply(Name == "Missing" ? """{"success":false,"code":10404}""" :
                    """{"success":true,"data":{"uid":"12345","keyCount":4,"gameMode":3}}""");
            }
            if (url.AbsolutePath == "/api/v1/self/users/synchronize")
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                if (request.Method != HttpMethod.Post || url.Query != "?gameMode=3" ||
                    body.RootElement.GetProperty("gameMode").GetInt32() != 3 || body.RootElement.EnumerateObject().Count() != 1 ||
                    request.Headers.GetValues("uid").Single() != (Name == "Second" ? "54321" : "12345"))
                    throw new Exception("incorrect mania synchronization request");
                Syncs++;
                return Reply(SyncResponse);
            }
            if (url.AbsolutePath != "/api/v1/self/maps/recommend" || request.Method != HttpMethod.Get)
                throw new Exception("unexpected AlphaOSU request");
            if (request.Headers.CacheControl?.NoCache != true) throw new Exception("stale response permitted");
            Searches++;
            Uid = request.Headers.GetValues("uid").Single();
            Query = Uri.UnescapeDataString(url.Query);
            if (Hold)
            {
                try { await Task.Delay(Timeout.Infinite, ct); }
                finally { Cancelled = ct.IsCancellationRequested; }
            }
            if (Response != null) return Reply(Response);
            int keys = Query.Contains("keyCount=4&") ? 4 : 7;
            bool second = Query.Contains("current=2&");
            var list = Enumerable.Range(0, second ? 1 : 20).Select(i =>
            {
                int n = i == 1 ? 0 : second ? 20 : i;
                int id = (keys == 4 ? 1700 : 1500) + n;
                string mod = (i % 4) switch { 1 => "DT", 3 => "HT", _ => "NM" };
                string[] titles = ["Night Flight", "Night Flight", "Blue Horizon", "Daybreak", "A - B", "Polar Light",
                    "Through the Glass", "Sea of Stars", "Luminous", "Rainfall"];
                return new
                {
                    id = $"{id}/{mod}/{keys}/3", keyCount = keys, mod = new[] { mod },
                    mapName = (second ? "Epilogue" : titles[i % 10]) + $" - [{keys}K] " +
                        new[] { "Another", "Another", "Insane", "Extra", "Evening - Sky" }[i % 5],
                    mapLink = $"https://osu.ppy.sh/beatmaps/{id}",
                    mapCoverUrl = $"https://assets.ppy.sh/beatmaps/{700 + n}/covers/cover.jpg",
                    bpm = 172 + n, length = 147 + n, difficulty = 5.72 + n * .04, sliderRatio = .23,
                    currentPP = i == 0 && Syncs > 0 ? NewPp ?? 312.59 : i % 3 == 1 ? (double?)null : 312.59 + i,
                    currentAccuracy = i % 3 == 1 ? (double?)null : .9511,
                    predictPP = 374.98 + i * 1.32, predictAccuracy = .9784, newRecordPercent = .93 - i * .02,
                    passPercent = .86 - i * .01, ppIncrement = 10.5 - i * .5, ppIncrementExpect = 8.4 - i * .4,
                    accurate = i != 3
                };
            }).ToArray();
            return Reply(JsonSerializer.Serialize(new { success = true, data = new { list, total = 21, next = second ? -1 : 2 } }));
        }
    }

    public static async Task Run(Action<bool,string> check)
    {
        var server = new Server();
        using var http = new HttpClient(server);
        var alpha = new AlphaOsu(http);
        var request = new PpQuery("Test Player", 7, MinStars: 5.5, MaxStars: 8, MinPass: 23, MaxRecord: 95);
        var first = await alpha.Search(request, 1, default);
        check(server.Name == "Test Player" && server.Uid == "12345" && server.Query.Contains("difficulty=5.5,8") &&
            server.Query.Contains("passPercent=0.23,1") && server.Query.Contains("newRecordPercent=0.2,0.95") &&
            server.Query.Contains("keyCount=7") && server.Query.Contains("gameMode=3") && server.Query.Contains("rule=4"),
            "AlphaOSU public name lookup, mania rule and ranges");
        check(first.Total == 21 && first.More && first.Rows.Length == 20 &&
            first.Rows[0].Map is { Id: 1500, Set: 700, Keys: 7, Title: "Night Flight", Diff: "[7K] Another", Ln: 23 } &&
            first.Rows[4].Map is { Title: "A - B", Diff: "[7K] Evening - Sky" }, "AlphaOSU difficulty and set IDs, title separators, LN");
        check(first.Rows[0] is { Mods: "NM", PredictedPp: 374.98, Expected: 8.4, Gain: 10.5, Pass: .86, Record: .93 } &&
            first.Rows[1] is { Mods: "DT", CurrentPp: null, Map.Id: 1500 } && first.Rows[3].LowConfidence,
            "AlphaOSU keeps separate mods, unknown scores, forecasts and confidence");
        var next = await alpha.Search(request, 2, default);
        check(!next.More && next.Rows.Single().Map.Id == 1520 && server.Logins == 1, "AlphaOSU next page reuses player");
        check(server.Syncs == 0, "ordinary search and paging do not consume refresh quota");
        server.NewPp = 358.18;
        var fresh = await alpha.Search(request with { Player = "Second" }, 1, default, synchronize: true);
        check(server.Syncs == 1 && server.Uid == "54321" && fresh.Rows[0].CurrentPp == 358.18 &&
            server.Query.Contains("keyCount=7") && server.Query.Contains("difficulty=5.5,8"),
            "AlphaOSU sync resolves current player before fetching updated 7K recommendations");
        server.SyncResponse = """{"success":false,"code":10513}""";
        int reads = server.Searches;
        try { await alpha.Search(request, 1, default, synchronize: true); throw new Exception("sync denial ignored"); }
        catch (IOException e)
        {
            check(e.Message.Contains("同步过于频繁") && server.Syncs == 2 && server.Searches == reads,
                "AlphaOSU sync limit does not trigger retries or present stale scores as refreshed");
        }
        var empty = await alpha.Search(new("New Player", 0, "A&B + 中文", true), 1, default);
        check(empty.Rows.Length == 0 && empty.Unmatched == 20 && server.Name == "New Player" &&
            server.Query.Contains("keyCount=4,7") && server.Query.Contains("hidePlayed=1") && server.Query.Contains("search=A&B + 中文"),
            "AlphaOSU rejects irrelevant fallback results and supports both key modes");
        async Task<bool> Reject<T>(PpQuery q) where T : Exception
        {
            try { await alpha.Search(q, 1, default); return false; }
            catch (T) { return true; }
        }
        int before = server.Logins;
        check(await Reject<ArgumentException>(request with { MinStars = 12 }) &&
            await Reject<ArgumentException>(request with { MinPass = double.NaN }) &&
            await Reject<ArgumentException>(request with { Player = " " }) && before == server.Logins,
            "AlphaOSU validates before making requests");
        check(await Reject<IOException>(request with { Player = "Missing" }), "AlphaOSU unknown or unranked player");
        server.Response = """{"success":true,"data":{"list":[],"total":0,"next":-1}}""";
        check((await alpha.Search(request, 1, default)).Rows.Length == 0, "AlphaOSU empty page");
        server.Response = """{"success":true,"data":{"list":[{"mapLink":"file:///bad"}],"total":1}}""";
        check(await Reject<InvalidDataException>(request), "AlphaOSU malformed response cannot become a download");
    }

    public static async Task Live(Action<bool,string> check)
    {
        var alpha = new AlphaOsu();
        foreach (int keys in new[] { 7, 4 })
        {
            var result = await alpha.Search(new("Jakads", keys), 1, default);
            Console.WriteLine($"{keys}K: {result.Rows.Length}/{result.Total}, skipped {result.Skipped}");
            check(result.Rows.Length > 0 && result.Skipped == 0 && result.Rows.All(r =>
                r.Map.Keys == keys && r.Map.Id > 0 && r.Map.Set > 0 && r.Pass >= .2 && r.Record >= .2),
                $"AlphaOSU live {keys}K with valid IDs and predictions");
            if (result.More)
            {
                var next = await alpha.Search(result.Query, 2, default);
                check(next.Rows.Any(r => !result.Rows.Contains(r)), $"AlphaOSU live {keys}K pagination");
            }
        }
    }
}
