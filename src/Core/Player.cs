namespace Mania;

public sealed record DanRating(string? Label, double? Value, bool Beyond, int? Have, int? Need, int? Full, int? Total);
public sealed record KeyRating(int Keys, double? Overall, int? Plays, bool? Provisional,
    Dictionary<string, double?> Msd, Dictionary<string, double?> Patterns, DanRating? Rice, DanRating? Ln);
public sealed record PlayerProfile(int Id, string? Name, string Status, bool? Tracked,
    DateTimeOffset? Computed, Dictionary<int, KeyRating> Modes);
public sealed record RatingPoint(DateTimeOffset Time, double? Overall, Dictionary<string,double?> Ratings);
public sealed record PlayerPlay(int Id, int Set, int Keys, string Title, string Artist, string Version,
    double? Accuracy, double? Rate, double? Pp, double? Rating, string Mods, string? Rank,
    DateTimeOffset? Played, string? Excluded);

public static class PlayerApi
{
    const string Root = "https://api.mania-tracker.com/api/public/v1/players/";

    public static string LazerAccount(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return "";
        try
        {
            using var file = new FileStream(Path.Combine(directory, "game.ini"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            while (reader.ReadLine() is { } line)
            {
                var i = line.IndexOf('=');
                if (i > 0 && line[..i].Trim().Equals("Username", StringComparison.OrdinalIgnoreCase))
                {
                    var value = line[(i + 1)..].Trim();
                    if (value.Length > 0) return "@" + value.TrimStart('@');
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return "";
    }
    public static string Account(string raw)
    {
        var name = raw.Trim();
        if (name.Length > 0 && name.All(char.IsAsciiDigit))
        {
            if (int.TryParse(name,out int id) && id > 0) return id.ToString();
            throw new ArgumentException("请输入有效的 osu! 用户 ID");
        }
        if (name.StartsWith('@')) name = name[1..].Trim();
        if (name.Length is 0 or > 32 || name.Any(c => !(char.IsAsciiLetterOrDigit(c) || " -_[]".Contains(c))))
            throw new ArgumentException("请输入 osu! 玩家名或数字 ID");
        return "@" + name;
    }
    static async Task<byte[]> Fetch(string key, string user, string endpoint, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("请在软件设置中填写 Tracker 个人密钥");
        var account = Account(user);
        var path = account[0]=='@' ? "@" + Uri.EscapeDataString(account[1..]) : account;
        try { return await Net.FetchPlayer(Root + path + "/" + endpoint,key,ct).ConfigureAwait(false); }
        catch (System.Net.Http.HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
        { throw new IOException("未找到该玩家，或玩家隐藏了评分。可核对 ID 后重试。"); }
    }
    static int? Count(JsonElement obj, string name) => obj.Num(name) is >= 0 and <= int.MaxValue and var n ? (int)n : null;
    static bool? Flag(JsonElement obj, string name) => obj.Field(name).ValueKind switch
    {
        JsonValueKind.True => true, JsonValueKind.False => false, _ => null
    };
    static DateTimeOffset? Date(string? raw) => DateTimeOffset.TryParse(raw,
        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time.ToLocalTime() : null;
    static Dictionary<string,double?> Values(JsonElement obj)
    {
        var result = new Dictionary<string,double?>(StringComparer.OrdinalIgnoreCase);
        if (obj.ValueKind == JsonValueKind.Object)
            foreach (var entry in obj.EnumerateObject()) result[entry.Name] = obj.Num(entry.Name);
        return result;
    }
    static DanRating? Dan(JsonElement obj)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        var window = obj.Field("clearWindow");
        var skills = window.Field("skills");
        return new(obj.Text("label"), obj.Num("value"), Flag(obj,"beyondTable") == true, Count(window,"have"),
            Count(window,"need"), Count(skills,"full"), Count(skills,"total"));
    }
    public static PlayerProfile ParseProfile(byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        if (root.Id("userId") <= 0) throw new InvalidDataException("Tracker 未返回玩家身份信息");
        var modes = new Dictionary<int,KeyRating>();
        var keys = root.Field("keymodes");
        if (keys.ValueKind == JsonValueKind.Object)
            foreach (var pair in keys.EnumerateObject())
            {
                if (!int.TryParse(pair.Name,out int k) || k is < 1 or > 18 || pair.Value.ValueKind != JsonValueKind.Object) continue;
                var m = pair.Value;
                modes[k] = new(k,m.Num("overall"),Count(m,"analyzedPlays"),Flag(m,"provisional"),
                    Values(m.Field("msd")),Values(m.Field("patterns")),Dan(m.Field("dan").Field("rc")),Dan(m.Field("dan").Field("ln")));
            }
        return new(root.Id("userId"),root.Text("username"),root.Text("status") ?? "",Flag(root,"tracked"),
            Date(root.Text("computedAt")),modes);
    }
    static void Check(JsonElement root, int id, int? keys, string field)
    {
        if (root.Id("userId") != id || keys != null && root.Id("keyCount") != keys ||
            root.Field(field).ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("玩家、键数或返回格式不匹配");
    }
    public static RatingPoint[] ParseHistory(byte[] bytes, int id, int keys)
    {
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        Check(root,id,keys,"points");
        var result = new List<RatingPoint>();
        foreach (var p in root.Field("points").Items())
            if (Date(p.Text("recordedAt")) is { } time)
                result.Add(new(time,p.Num("overall"),Values(p.Field("ratings"))));
        return result.OrderBy(p=>p.Time).ToArray();
    }
    public static PlayerPlay[] ParsePlays(byte[] bytes, int id, int keys, bool recent)
    {
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        Check(root,id,recent ? null : keys,"plays");
        return root.Field("plays").Items().Where(p => p.Id("keyCount") == keys).Select(p => new PlayerPlay(
            p.Id("beatmapId"),p.Id("beatmapsetId"),keys,p.Text("title") ?? "—",p.Text("artist") ?? "—",p.Text("version") ?? "—",
            p.Num("accuracy"),p.Num("rate"),p.Num("pp"),p.Num("ssr"),string.Join(" ",p.Field("mods").Items()
                .Select(m=>m.ValueKind == JsonValueKind.String ? m.GetString() : m.Text("acronym"))),
            p.Text("rank"),Date(p.Text(recent ? "setAt" : "playedAt")),p.Text("excluded"))).ToArray();
    }
    public static async Task<PlayerProfile> Profile(string key, string user, CancellationToken ct)
    {
        var profile = ParseProfile(await Fetch(key,user,"skills",ct).ConfigureAwait(false));
        if (int.TryParse(Account(user), out int id) && profile.Id != id)
            throw new InvalidDataException("返回的玩家 ID 不一致");
        return profile;
    }
    public static async Task<RatingPoint[]> History(string key, int id, int keys, CancellationToken ct) =>
        ParseHistory(await Fetch(key,id.ToString(),$"skill-history?keys={keys}&days=90",ct).ConfigureAwait(false),id,keys);
    public static async Task<PlayerPlay[]> Plays(string key, int id, int keys, bool recent, CancellationToken ct)
    {
        var path = recent ? "recent?limit=100" : $"skill-plays?keys={keys}&limit=30";
        return ParsePlays(await Fetch(key,id.ToString(),path,ct).ConfigureAwait(false),id,keys,recent);
    }
}
