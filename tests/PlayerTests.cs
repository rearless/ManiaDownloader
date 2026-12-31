using Mania;
using System.IO;
using System.Net;
using System.Net.Http;

static class PlayerTests
{
    sealed class Tracker(Func<int, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<Version> Attempts { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method != HttpMethod.Get || request.RequestUri?.AbsoluteUri != ProfileUrl ||
                request.Headers.Authorization?.ToString() != "Bearer fixture")
                throw new Exception("unexpected player request");
            Attempts.Add(request.Version);
            return Task.FromResult(reply(Attempts.Count));
        }
    }

    const string ProfileUrl = "https://api.mania-tracker.com/api/public/v1/players/@unit/skills";
    static async Task CheckRetries(Action<bool,string> check)
    {
        static async Task<PlayerProfile> Query(Tracker server, CancellationToken ct = default)
        {
            using var client = new HttpClient(server);
            return PlayerApi.ParseProfile(await Net.FetchPlayer(ProfileUrl, "fixture", ct, client));
        }

        var slow = new Tracker(attempt => attempt == 1 ? throw new TaskCanceledException("timeout")
            : new() { Content = new StringContent("""{"userId":101,"username":"unit"}""") });
        var result = await Query(slow);
        check(result.Id == 101 && slow.Attempts.SequenceEqual([HttpVersion.Version20, HttpVersion.Version11]),
            "player timeout retries the same authenticated URL once with HTTP/1.1");

        var lost = new Tracker(_ => throw new HttpRequestException(HttpRequestError.ConnectionError));
        try { await Query(lost); throw new Exception("connection failure ignored"); }
        catch (HttpRequestException) { check(lost.Attempts.Count == 2, "player connection failure has a bounded retry"); }

        var missing = new Tracker(_ => new(HttpStatusCode.NotFound));
        try { await Query(missing); throw new Exception("missing player ignored"); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        { check(missing.Attempts.Count == 1, "no retry for an unknown or private player"); }

        using var stop = new CancellationTokenSource();
        var cancelled = new Tracker(_ => { stop.Cancel(); throw new OperationCanceledException(stop.Token); });
        try { await Query(cancelled, stop.Token); throw new Exception("player cancellation ignored"); }
        catch (OperationCanceledException) { check(cancelled.Attempts.Count == 1, "changing players cancels without retry"); }
    }

    public static async Task Run(Store store, Action<bool,string> check)
    {
        string file = Path.Combine(store.Root,"game.ini");
        File.WriteAllText(file,"[General]\nOtherKey = ignored\nUsername = 12345\n");
        var bytes=File.ReadAllBytes(file);
        check(PlayerApi.LazerAccount(store.Root)=="@12345" && File.ReadAllBytes(file).SequenceEqual(bytes),
            "lazer account read-only, numeric names preserved");
        check(PlayerApi.LazerAccount(Path.Combine(store.Root,"missing"))=="","missing game configuration allows manual entry");
        check(PlayerApi.Account("  Level [7]  ")=="@Level [7]" && PlayerApi.Account("@12345")=="@12345" &&
            PlayerApi.Account("00123")=="123","lookup by username and numeric ID");
        foreach (string input in new[] {"", "@", "../skills","@abc?d=1","0"})
        {
            try { PlayerApi.Account(input); throw new Exception("accepted invalid account"); }
            catch (ArgumentException) { }
        }
        check(true,"invalid account paths rejected");
        var player = PlayerApi.ParseProfile("""
        {"userId":101,"username":"unit","computedAt":"2026-01-02T12:34:00Z","tracked":true,"status":"ready",
        "keymodes":{"4":{"overall":null},"6":{"provisional":true,"analyzedPlays":0},
        "7":{"overall":8.5,"analyzedPlays":104,"msd":{"Overall":12.7,"EtternaOverall":8.5,"Stream":9.5},
        "patterns":{"ln":5.25,"jack":null,"newType":7},"dan":{"rc":{"value":4.0,"label":"4","beyondTable":false,
        "clearWindow":{"have":4,"need":12,"skills":{"full":1,"total":3}}},"ln":null}}}}
        """u8.ToArray());
        var seven=player.Modes[7];
        check(player.Modes.Count==3 && seven.Overall==8.5 && seven.Msd["Overall"]==12.7 &&
            seven.Plays==104 && player.Computed.HasValue && player.Tracked==true,"profile headline kept separate from MSD Overall");
        check(seven.Rice is {Label:"4",Have:4,Need:12,Full:1,Total:3} && seven.Ln == null,
            "independent dan ratings and clear-window samples");
        check(player.Modes[6].Provisional==true && player.Modes[4].Overall==null &&
            seven.Patterns["ln"]==5.25 && seven.Patterns["jack"]==null && seven.Patterns["newType"]==7,
            "provisional and missing ratings kept distinct, new patterns retained");
        var pending=PlayerApi.ParseProfile("""{"userId":22,"status":"pending","keymodes":{}}"""u8.ToArray());
        check(pending.Modes.Count==0 && pending.Computed==null && pending.Status=="pending", "unrated player does not get fictional scores");
        var history = """
        {"userId":101,"keyCount":7,"points":[{"recordedAt":"2026-01-03T12:00:00Z","overall":12.7,"ratings":{"Stream":4.56}},
        {"recordedAt":"2026-01-01T12:00:00Z","overall":null},{"recordedAt":"unknown","overall":8.5}]}
        """u8.ToArray();
        var points = PlayerApi.ParseHistory(history,101,7);
        check(points.Length==2 && points[0].Overall==null && points[1].Overall==12.7 && points[1].Ratings["Stream"]==4.56,
            "history ordered by true timestamp with unmodified values");
        try { PlayerApi.ParseHistory(history,101,4); throw new Exception("mixed key modes"); }
        catch (InvalidDataException) { check(true,"wrong mode history rejected"); }
        var plays = """
        {"userId":101,"keyCount":7,"plays":[{"beatmapId":12,"keyCount":7,"accuracy":0.9834,"pp":null,"ssr":15.25,"mods":["DT"],"rate":1.5,
        "playedAt":"2026-01-01T00:00:00Z","setAt":"2026-01-02T12:00:00Z","rank":"S"},{"keyCount":4,"beatmapId":1}]}
        """u8.ToArray();
        var score = PlayerApi.ParsePlays(plays,101,7,false).Single();
        var recent = PlayerApi.ParsePlays(plays,101,7,true).Single();
        check(score is { Mods:"DT", Pp:null, Rating:15.25, Accuracy:0.9834, Rate:1.5 } && recent.Rank=="S" &&
            score.Played<recent.Played && recent.Id==12, "plays isolate modes, rates, accuracy and feed-specific timestamps");
        try { PlayerApi.ParsePlays(plays,202,7,true); throw new Exception("mixed accounts"); }
        catch (InvalidDataException) { check(true,"other player's scores rejected"); }
        try { await PlayerApi.Profile("","@unit",default); throw new Exception("missing token"); }
        catch (InvalidOperationException) { check(true,"missing API key handled locally"); }
        await CheckRetries(check);
    }
}
