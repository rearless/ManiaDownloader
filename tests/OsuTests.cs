using System.IO;
using System.Net;
using System.Net.Http;
using System.Web;
using Mania;

static class OsuTests
{
    internal sealed class Server : HttpMessageHandler
    {
        public int Tokens, Refreshes, Revocations, Profiles;
        public bool RejectNext, RejectRefresh, Throttled, Empty = true;
        public string ProfileKey = "", SearchQuery = "";
        public int Lifetime = 3600;
        public string? RefreshedScope;
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? Chat;
        public Func<Uri,string?>? Fixture;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            if (Chat != null && uri.Host == "notify.ppy.sh" && uri.Scheme is "https" or "wss" &&
                request.Headers.Authorization?.ToString() == $"Bearer access-{Tokens}")
                return await Chat(request, ct);
            if (uri.GetLeftPart(UriPartial.Authority) != "https://osu.ppy.sh") throw new Exception("Unexpected API origin");
            var path = uri.AbsolutePath;
            var query = HttpUtility.ParseQueryString(uri.Query);
            static HttpResponseMessage Json(string body) => new() { Content = new StringContent(body) };
            if (path == "/oauth/token")
            {
                var args = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(ct));
                if (request.Headers.Authorization != null || args["client_id"] != "23" ||
                    args["client_secret"] != "test-only-secret" || request.Method != HttpMethod.Post)
                    throw new Exception("Invalid token request");
                if (args["grant_type"] == "authorization_code")
                {
                    if (args["code"] != "fixture+code" || args["redirect_uri"] != OsuCallback.Redirect)
                        throw new Exception("Wrong callback data");
                }
                else if (args["grant_type"] == "refresh_token" && args["refresh_token"] == $"refresh-{Tokens}")
                {
                    Refreshes++;
                    RefreshedScope = args["scope"];
                    if (RejectRefresh) return new(HttpStatusCode.BadRequest);
                }
                else throw new Exception("Unexpected grant");
                Tokens++;
                return Json($$"""{"access_token":"access-{{Tokens}}","refresh_token":"refresh-{{Tokens}}","expires_in":{{Lifetime}}}""");
            }
            if (request.Headers.Authorization?.ToString() != $"Bearer access-{Tokens}" ||
                !request.Headers.Contains("x-api-version")) throw new Exception("Missing access token");
            if (RejectNext) { RejectNext = false; return new(HttpStatusCode.Unauthorized); }
            if (Throttled) return new(HttpStatusCode.TooManyRequests);
            if (Chat != null && (path == "/api/v2/friends" || path.StartsWith("/api/v2/chat/")))
                return await Chat(request, ct);
            if (Fixture?.Invoke(uri) is string body) return Json(body);
            if (path == "/api/v2/oauth/tokens/current" && request.Method == HttpMethod.Delete)
            {
                Revocations++;
                return new(HttpStatusCode.NoContent);
            }
            if (path is "/api/v2/me/mania" or "/api/v2/users/123/mania")
            {
                Profiles++;
                ProfileKey = query["key"] ?? "";
                return Json("""
                    {"id":42,"username":"DemoPlayer","country_code":"CN","statistics":{"pp":3589.42,"global_rank":10204,
                     "country_rank":826,"hit_accuracy":96.51,"play_count":1594,"play_time":392845}}
                    """);
            }
            if (path == "/api/v2/users/42/scores/best" && query["mode"] == "mania" && query["limit"] == "100")
                return Json("""
                [
                 {"beatmap":{"id":11,"beatmapset_id":1,"cs":7,"difficulty_rating":4.3,"version":"Another"},
                  "beatmapset":{"id":1,"title":"Daybreak","artist":"Example","creator":"Sample"},
                  "rank":"A","accuracy":0.9234,"mods":[{"acronym":"DT"}],"max_combo":466,"pp":186.42,"ended_at":"2025-04-18T13:45:00Z"},
                 {"beatmap":{"id":12,"cs":7,"difficulty_rating":4.5,"version":"Hyper"},"beatmapset":{"id":2,"title":"Blue Horizon","artist":"Example"},
                  "rank":"A","accuracy":0.9368,"mods":["HD"],"pp":172.22,"created_at":"2025-04-06T12:00:00Z"},
                 {"beatmap":{"id":13,"cs":7,"difficulty_rating":4.6,"version":"Insane"},"beatmapset":{"id":3,"title":"Afterglow","artist":"Example"},
                  "rank":"S","accuracy":0.95,"mods":[],"pp":148.53,"ended_at":"2025-01-01T12:00:00Z"},
                 {"beatmap":{"id":14,"cs":4,"difficulty_rating":2.6,"version":"Normal"},"beatmapset":{"id":4,"title":"Lost Signal","artist":"Example"},
                  "rank":"S","accuracy":0.99,"mods":[],"pp":56.43,"ended_at":"2025-01-19T12:00:00Z"}]
                """);
            if (path == "/api/v2/users/42/scores/recent" && query["include_fails"] == "1")
                return Json("""[{"beatmap_id":15,"beatmap":{"id":15,"cs":7,"difficulty_rating":7.5},"passed":false,"accuracy":0.45}]""");
            if (path == "/api/v2/beatmaps/11/scores/users/42" && query["mode"] == "mania")
                return Json("""{"position":102,"score":{"rank":"S","accuracy":0.985,"pp":225,"max_combo":648}}""");
            if (path == "/api/v2/beatmaps/11/scores/users/42/all" && query["ruleset"] == "mania")
                return Json(Empty ? """{"scores":[]}""" : """{"scores":[{"id":1}]}""");
            if (path.Contains("/scores/users/42")) return new(HttpStatusCode.NotFound);
            if (path == "/api/v2/beatmapsets/search" && query["m"] == "3" && query["s"] == "any")
            {
                SearchQuery = query["q"] ?? "";
                if (SearchQuery.StartsWith("cs=4 stars"))
                    return Json("""{"beatmapsets":[{"id":5,"title":"Practice Song","artist":"Example","beatmaps":[{"id":17,"mode":"mania","cs":4,"version":"Hard","difficulty_rating":2.5}]}],"cursor_string":null}""");
                if (query["cursor_string"] == "x+y/=")
                    return Json("""{"beatmapsets":[{"id":2,"title":"Daybreak","beatmaps":[{"id":19,"mode":"mania","cs":7}]}],"cursor_string":null}""");
                return Json("""
                    {"beatmapsets":[{"id":1,"title":"Daybreak","artist":"Example","beatmaps":[
                      {"id":10,"mode_int":0,"cs":4},{"id":11,"mode_int":3,"cs":7,"difficulty_rating":4.3,"version":"Another"}]}],
                     "cursor_string":"x+y/="}
                    """);
            }
            throw new Exception("Unexpected route " + path);
        }
    }

    internal static async Task SignIn(OsuAccount account, bool deny = false, bool wrongFirst = false, bool chat = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        string? state = null;
        string scope = chat ? "public identify friends.read chat.read chat.write chat.write_manage" : "public identify";
        var login = account.Login(23, chat && account.Connected ? "" : "test-only-secret", url =>
        {
            var uri = new Uri(url);
            var query = HttpUtility.ParseQueryString(uri.Query);
            if (uri.GetLeftPart(UriPartial.Path) != "https://osu.ppy.sh/oauth/authorize" ||
                query["client_id"] != "23" || query["response_type"] != "code" || query["scope"] != scope ||
                query["redirect_uri"] != OsuCallback.Redirect || url.Contains("secret") || query["state"]?.Length != 64)
                throw new Exception("Unexpected browser URL");
            state = query["state"];
        }, timeout.Token, chat);
        if (state == null) { await login; throw new Exception("Browser was not opened"); }
        if (wrongFirst)
        {
            foreach (string invalid in new[] { "?code=test&state=wrong", $"?code=test&state={state}&state=bad", $"?state={state}" })
            {
                using var response = await browser.GetAsync(OsuCallback.Redirect + invalid, timeout.Token);
                if (response.StatusCode != HttpStatusCode.BadRequest || login.IsCompleted)
                    throw new Exception("Unexpected callback accepted");
            }
        }
        string suffix = deny ? "error=access_denied" : "code=fixture%2Bcode";
        string html = await browser.GetStringAsync(OsuCallback.Redirect + $"?state={state}&{suffix}", timeout.Token);
        if (html.Contains(state) || html.Contains("fixture")) throw new Exception("Callback leaked data");
        await login;
    }

    public static async Task Run(Store store, Action<bool, string> check)
    {
        var server = new Server { Lifetime = 30 };
        using var http = new HttpClient(server);
        var account = new OsuAccount(store, http);
        using (var stop = new CancellationTokenSource())
        {
            var pending = account.Login(23, "test-only-secret", _ => stop.Cancel(), stop.Token);
            try { await pending; throw new Exception("Cancellation ignored"); }
            catch (OperationCanceledException) { check(!account.Connected, "OAuth cancel releases loopback"); }
        }
        try { await SignIn(account, deny: true); throw new Exception("Denial ignored"); }
        catch (InvalidOperationException e) when (e.Message.Contains("取消"))
        { check(!account.Connected && server.Tokens == 0, "OAuth denial never exchanges a code"); }
        await SignIn(account, wrongFirst: true);
        check(account.UserId == 42 && account.Username == "DemoPlayer" && server.Tokens == 1,
            "OAuth real loopback validates state, duplicate fields, missing code and identity");
        var raw = store.Read("osu-oauth", "");
        check(raw.Length > 0 && !raw.Contains("access-") && !raw.Contains("test-only-secret") && !raw.Contains("refresh-"),
            "OAuth DPAPI protects client and session in SQLite");
        account = new OsuAccount(store, http);
        server.Lifetime = 3600;
        var profiles = await Task.WhenAll(account.Profile("", default), account.Profile("123", default));
        check(profiles[0] is { GlobalRank: 10204, CountryRank: 826, Pp: 3589.42, Accuracy: 96.51 }
            && server.Refreshes == 1 && server.ProfileKey == "id", "restored account refreshes once across concurrent profile requests");
        server.RejectNext = true;
        await account.Profile("@123", default);
        check(server.Refreshes == 2 && server.ProfileKey == "username", "401 rotates token once and supports numeric username");
        var best = await account.Scores(42, false, default);
        var recent = await account.Scores(42, true, default);
        check(best.Length == 4 && best[0] is { Mods: "DT", Played: not null, Map.Keys: 7 } &&
            best[1] is { Mods: "HD", Played: not null } && !recent.Single().Passed, "modern and older score fields, mods and fails");
        var map = best[0].Map;
        check((await account.MyScore(map, default)) is { Position: 102, Accuracy: .985 } &&
            await account.MyScore(map with { Id = 999 }, default) == null, "personal score lookup and missing record");
        bool none = !await account.HasScores(11, default);
        server.Empty = false;
        check(none && await account.HasScores(11, default), "only a confirmed empty score array is counted as no online scores");
        try { await account.HasScores(12, default); throw new Exception("missing map counted"); }
        catch (HttpRequestException e) { check(e.StatusCode == HttpStatusCode.NotFound, "unknown maps stay separate"); }
        var session = new Session(store) { Osu = account };
        var f = new Filter { Keys = 7, Query = "Daybreak", Stars = new(3.8, 4.6) };
        await session.Search(f, OsuAccount.Source);
        check(session.More && session.Remote.Single().Id == 11 && server.SearchQuery == "Daybreak cs=7 stars>=3.8 stars<=4.6",
            "official search uses mode and numeric filters, excludes non-mania");
        await session.Search(f, OsuAccount.Source, true);
        check(!session.More && session.Remote.Count == 2 && session.Remote[1].Id == 19, "opaque cursor retained when loading next page");
        var index = LibraryIndex.Create(best.Select(x => x.Map with { Main = "Jack", Tags = ["Jack"] }).Append(
            new Chart { Id = 16, Set = 6, Keys = 7, Stars = 4.2, Tags = ["Jack"] }));
        var plan = Practice.Suggest(7, best, recent, index);
        check(plan.Stars == new RangePair(4.1,4.7) && plan.Patterns.Single().StartsWith("Jack") && plan.Rank(index.Maps, index).Single().Id == 16,
            "practice recommendation by key count, distinct charts, passed scores and known patterns");
        var other = map with { Id = 18, Set = 8, Stars = 4.5 };
        var suggestions = plan.Rank([map, other, other with { Id = 19, Set = 9, Tags = ["Jack"] },
            other with { Id = 20, Set = 10, Keys = 4 }, other with { Id = 21, Set = 11, Stars = 8 }], index, true);
        check(suggestions.Select(x => x.Id).SequenceEqual([19, 18]), "online recommendations exclude seen and mismatched maps and prioritize weak tags");
        check(Practice.Review(best, recent).Length == 2 && Practice.Suggest(5, best, recent, index).Count == 0,
            "review excludes failed plays and exact 95 percent, no rating for missing keys");
        check(await account.Logout() && !new OsuAccount(store).Connected && server.Revocations == 1 &&
            store.Read("osu-oauth", "!") == "", "logout revokes and removes saved credentials");
        await SignIn(account);
        server.RejectNext = server.RejectRefresh = true;
        try { await account.Profile("", default); throw new Exception("Rejected refresh ignored"); }
        catch (InvalidOperationException) { check(!account.Connected, "invalid refresh asks for new authorization"); }
        await SignIn(account);
        server.Throttled = true;
        try { await account.Profile("", default); throw new Exception("429 ignored"); }
        catch (IOException) { check(!await account.Logout() && !account.Connected, "rate limited logout still clears local credential"); }
        await ChatTests.Run(store, check);
    }
}
