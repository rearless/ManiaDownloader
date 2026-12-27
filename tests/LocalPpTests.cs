using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Web;
using Mania;

static class LocalPpTests
{
    internal sealed class Data
    {
        public int Revision, Searches, Reads;
        public bool Offline, TwoPages;
        public LibraryIndex Library() => LibraryIndex.Create(Enumerable.Range(1, 8).Select(i =>
            new Chart { Id = i, Set = i, Keys = 7, Stars = 4, Tags = [i <= 4 ? "Jack" : "Chordstream"], Owned = true }));
        public string? Reply(Uri uri)
        {
            if (uri.AbsolutePath.EndsWith("tokens/current")) return null;
            if (Offline) throw new HttpRequestException("fixture offline");
            var query = HttpUtility.ParseQueryString(uri.Query);
            object Map(int id, int keys, double stars, string status = "ranked") => new
            {
                id, beatmapset_id = id, cs = keys, mode = "mania", difficulty_rating = stars, version = "Another",
                count_circles = 900, count_sliders = 100, count_spinners = 0, status, bpm = 180, total_length = 150
            };
            object Score(int id, int keys, int misses, int revision = 0) => new
            {
                id = 5400000000L + id + revision * 100, beatmap = Map(id, keys, 4),
                beatmapset = new { id, title = $"Example {id}", artist = "Test" },
                rank = "S", pp = 150 - misses, accuracy = 1 - misses / 1000d, passed = true,
                statistics = new { perfect = 900 - misses, great = 100, miss = misses },
                mods = Array.Empty<string>(), ended_at = $"2026-01-02T12:0{revision}:30Z"
            };
            switch (uri.AbsolutePath)
            {
                case "/api/v2/me/mania":
                    return JsonSerializer.Serialize(new { id = 42, username = "DemoPlayer", statistics = new
                    {
                        pp = 2100 + Revision * 2, variants = new[] { new { mode = "mania", variant = "7k", pp = 2000 + Revision * 3 },
                            new { mode = "mania", variant = "4k", pp = 800 } }
                    } });
                case "/api/v2/users/42/scores/recent":
                    Reads++;
                    if (query["include_fails"] != "1") throw new Exception("Missing fails");
                    return JsonSerializer.Serialize(new[] { Score(9, 7, Revision == 0 ? 55 : 1, Revision) });
                case "/api/v2/users/42/scores/best":
                    if (TwoPages)
                    {
                        if (query["offset"] == "100") return JsonSerializer.Serialize(new[] { Score(1111, 7, 20) });
                        return JsonSerializer.Serialize(Enumerable.Range(1000, 100)
                            .Select(i => new { id = i, beatmap = Map(i, 4, 6), pp = 500, accuracy = .98, rank = "S" }));
                    }
                    return JsonSerializer.Serialize(Enumerable.Range(1, 8).Select(i => Score(i, 7, i <= 4 ? 5 : 60))
                        .Append(Score(10, 4, 90)));
                case "/api/v2/beatmapsets/search":
                    if (query["m"] != "3" || query["s"] != "ranked") throw new Exception("Invalid catalog filter");
                    Searches++;
                    int keys = query["q"]!.Contains("cs=7") ? 7 : 4;
                    return JsonSerializer.Serialize(new { beatmapsets = Enumerable.Range(1, 30).Select(i => new
                    {
                        id = keys * 100 + i, title = $"Skyline {i:00}", artist = "Example",
                        beatmaps = new[] { Map(keys * 100 + i, keys, 3.4 + .05 * i, i == 30 ? "loved" : "ranked") }
                    }) });
                default: throw new Exception("Unexpected route");
            }
        }
    }

    public static async Task Live(Store store, Action<bool, string> check)
    {
        var profile = new Store(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManiaDownloader"));
        var osu = new OsuAccount(profile);
        check(osu.Connected, "existing osu! connection");
        var maps = profile.Read("scan-v4", new Dictionary<string,CachedFile>()).Values.SelectMany(f => f.Maps);
        var index = LibraryIndex.Create(maps);
        index.ReadCommunity(profile.LoadSettings().DataFolder);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(80));
            var report = await new LocalPp(store, osu).Search(new("", 0, MinPass: 0, MinRecord: 0), index, timeout.Token);
            var scores = report.Scores;
            var catalog = store.Read<LocalCatalog?>(LocalPp.Catalog, null);
            Console.WriteLine($"BP {scores.Best.Length} | recent {scores.Recent.Length} | online candidates {catalog?.Maps.Length} | rows {report.Rows.Length}");
            Console.WriteLine($"SQLite JSON {JsonSerializer.SerializeToUtf8Bytes(scores).Length + JsonSerializer.SerializeToUtf8Bytes(catalog).Length} bytes");
            foreach (int keys in new[] { 4, 7 })
            {
                var all = scores.Recent.Concat(scores.Best).Where(s => s.Map.Keys == keys).ToArray();
                Console.WriteLine($"{keys}K | scores {all.Length}, with judgements {all.Count(s => s.PpAccuracy != null)}, variant {scores.Profile.ForKeys(keys) != null}, recommendations {report.Rows.Count(r => r.Map.Keys == keys)}");
                var top = report.Rows.Where(r => r.Map.Keys == keys).Take(20).ToArray();
                Console.WriteLine($"first page | estimated stars {top.Count(r => r.Map.Estimated)}, positive total gain {top.Count(r => r.Gain > 0)}");
                Console.WriteLine(report.Errors.SingleOrDefault(e => e.Keys == keys)?.Label);
            }
            check(scores.Best.Length + scores.Recent.Length > 0, "official mania history");
            check(catalog?.Maps.Length > 0 && report.Notice.Length == 0, "official ranked search");
            check(report.Rows.Length > 0 && report.Rows.All(r => double.IsFinite(r.PredictedPp)), "finite local predictions");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var name in new[] { "mania.sqlite", "mania.sqlite-shm", "mania.sqlite-wal" })
                File.Delete(Path.Combine(store.Root, name));
        }
    }

    public static async Task Run(Store store, Action<bool, string> check)
    {
        var data = new Data();
        using var client = new HttpClient(new OsuTests.Server { Fixture = data.Reply });
        var osu = new OsuAccount(store, client);
        var engine = new LocalPp(store, osu);
        var index = data.Library();
        var query = new PpQuery("DemoPlayer", 0, HidePlayed: true, MinPass: 0, MinRecord: 0);
        await OsuTests.SignIn(osu);
        var report = await engine.Search(query, index, default);
        check(report.Scores.Profile.ForKeys(7) == 2000 && report.Scores.Profile.ForKeys(4) == 800 &&
            report.Scores.Profile.ForKeys(0) == 2100, "official PP variants are separate from total");
        var first = report.Scores.Best.First();
        check(first.ScoreId == 5400000001 && Math.Abs(first.PpAccuracy!.Value - .98875) < 1e-9 &&
            first.Map is { Objects: 1000, Ln: 10 }, "modern judgements and 64-bit score IDs");
        var legacy = OsuAccount.ParseScore(JsonSerializer.Deserialize<JsonElement>(
            """{"statistics":{"count_geki":895,"count_300":100,"count_miss":5},"mods":["DT"]}"""));
        check(first.PpAccuracy == legacy.PpAccuracy && legacy.Rate == 1.5, "legacy judgements and speed");
        check(report.Rows.Length == 58 && report.Rows.All(r => r.Map.Status == "Ranked" && r.Mods == "NM" &&
            r.Map.Id > 100 && r.Pass is >= 0 and <= 1 && r.Record == 1) && report.Summary.Contains("擅长 Jack"),
            "local model ranks both keys, skips played and loved, learns strengths from library");
        check(report.Page(1).Rows.Length == 20 && !report.Page(3).More && report.Page(3).Rows.Length == 18 &&
            report.Rows.SequenceEqual(report.Rows.OrderByDescending(r => r.Expected)), "sorted in memory and paged");
        check(report.Errors.Single(e => e.Keys == 4).Count == 0 &&
            report.Errors.Single(e => e.Keys == 7) is { Count: 9, Accuracy: > 0, Pp: > 0 },
            "holdout reports errors only for key counts with independent training data");
        var model = new LocalPpModel(7, report.Scores.Best, [], index);
        var blank = new LocalBest([]);
        double Prediction(string tag) => model.Predict(first.Map with { Tags = [tag] }, blank).PredictedAccuracy!.Value;
        check(Prediction("Jack") > Prediction("LN") && Prediction("LN") > Prediction("Chordstream"),
            "patterns correct predictions at fixed stars, missing pattern uses personal baseline");
        var longNotes = new LocalPpModel(7, report.Scores.Best.Select(s =>
            s with { Map = s.Map with { Ln = s.Map.Id <= 4 ? 70 : 0 } }), [], new());
        var favored = longNotes.Predict(first.Map with { Ln = 80 }, blank);
        check(favored.PredictedAccuracy > longNotes.Predict(first.Map, blank).PredictedAccuracy &&
            favored.Explanation.Contains("LN") && favored.Explanation.Contains("结算准确率"), "LN ratio and two accuracy measures");
        var failed = new LocalPpModel(7, report.Scores.Best, [first with { Rank = "F", Pp = null }], index);
        check(failed.Count == model.Count && failed.Predict(first.Map, blank).Pass < model.Predict(first.Map, blank).Pass,
            "failures affect pass probability without replacing successful observations");
        check(new LocalPpModel(4, report.Scores.Best.Take(8), [], index).Count == 0, "no cross-key fallback");
        check(Math.Abs(LocalPpModel.Performance(1.15, .9, 1500) - 4.4) < .0001 &&
            LocalPpModel.Performance(5, .79, 2500) == 0, "mania PP formula, length and accuracy floor");
        var best = new LocalBest([first with { Pp = 100 }, first with { Pp = 95 }, report.Scores.Best[1] with { Pp = 80 }]);
        check(best.Gain(1, 90) == 0 && Math.Abs(best.Gain(2, 110) - 29) < 1e-8 &&
            Math.Abs(best.Gain(3, 90) - (90 * .95 + 80 * .95 * .95 - 80 * .95)) < 1e-8,
            "weighted gain replaces same difficulty, deduplicates and inserts new scores");
        var full = new LocalBest(Enumerable.Range(1, 100).Select(id => first with { Map = first.Map with { Id = id }, Pp = 100 }));
        check(full.Gain(101, 99) == 0 && Math.Abs(full.Gain(101, 105) - 5) < 1e-8, "101st drops out of weighted BP");
        var same = await engine.Search(query, index, default, report);
        check(!same.Changed && same.Rows == report.Rows && data.Searches == 2, "no rebuild or catalog query for unchanged scores");
        data.Revision++;
        var updated = await engine.Search(query, index, default, same);
        double Acc(LocalReport r, int id) => r.Rows.Single(x => x.Map.Id == id).PredictedAccuracy!.Value;
        check(updated.Changed && updated.Scores.Recent.Length == 2 && updated.Status.Contains("+2.00") &&
            Acc(updated, 710) > Acc(report, 710) && Acc(updated, 410) == Acc(report, 410),
            "7K recent change outside BP recalculates only 7K accuracy");
        data.Offline = true;
        var cached = await new LocalPp(store, osu).Search(query with { Keys = 7, Search = "line 09" }, index, default);
        check(cached.Rows.Single().Map.Id == 709 && cached.Notice.Contains("缓存"), "offline search from SQLite with text filter");
        data.Offline = false;
        data.TwoPages = true;
        var paged = await engine.Search(query with { Keys = 7 }, index, default);
        check(paged.Scores.Best.Length == 101 && paged.Rows.Length > 0 && paged.Notice.Contains("第 100 名") &&
            paged.Rows.All(r => r.Gain == 0) && paged.Rows.SequenceEqual(paged.Rows.OrderByDescending(r => r.PredictedPp * r.Pass)),
            "second BP page provides minority-key samples and zero total gains are labelled");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try { await engine.Search(query, index, cancel.Token); throw new Exception("cancel ignored"); }
        catch (OperationCanceledException) { check(true, "cancel never turns into stale results"); }
        await osu.Logout();
        check(store.Read<LocalScores?>(LocalPp.Personal, null) == null, "logout removes cached personal results");
        try { await engine.Search(query, index, default); throw new Exception("logout ignored"); }
        catch (InvalidOperationException) { check(true, "logged out user cannot read previous player's report"); }
    }
}
