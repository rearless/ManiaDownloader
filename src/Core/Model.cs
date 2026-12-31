global using System.IO;
global using System.Text;
global using System.Text.Json;
global using System.Text.Json.Serialization;
global using System.Globalization;
global using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Mania;

public record Stats(int Count, double Nps, int Peak, double Repeat, double Overlap, double Left,
    double Right, double MeanDelta, double Chords, double Variation, int Windows, double Peak4);

public record Chart
{
    public int Id
    {
        get; init;
    }
    public int Set
    {
        get; init;
    }
    public string Title { get; init; } = "—";
    public string Artist { get; init; } = "—";
    public string Mapper { get; init; } = "—";
    public string Diff { get; init; } = "—";
    public string Source { get; init; } = "";
    public int Keys
    {
        get; init;
    }
    public double? Stars
    {
        get; init;
    }
    public bool Estimated
    {
        get; init;
    }
    public double? Bpm
    {
        get; init;
    }
    public double? Od
    {
        get; init;
    }
    public double? Ln
    {
        get; init;
    }
    public double? Seconds
    {
        get; init;
    }
    public int? Objects { get; init; }
    public bool Converted { get; init; }
    public double? Dan
    {
        get; init;
    }
    public string? DanName
    {
        get; init;
    }
    public double? Rating
    {
        get; init;
    }
    public long? Plays
    {
        get; init;
    }
    public long? Favs
    {
        get; init;
    }
    public string? Status
    {
        get; init;
    }
    public string? Date
    {
        get; init;
    }
    public string? RankedDate
    {
        get; init;
    }
    public string? Main
    {
        get; init;
    }
    public bool MainFromSearch { get; init; }
    public string[] Tags { get; init; } = [];
    public string[] Raw { get; init; } = [];
    public Dictionary<string, double> Strength { get; init; } = [];
    public Stats? Analysis
    {
        get; init;
    }
    public string Hash { get; init; } = "";
    public string ReplayMd5 { get; init; } = "";
    // Read from the selected difficulty when opening its audio, including older library entries.
    internal int PreviewTime { get; init; } = -1;
    public string? Path
    {
        get; init;
    }
    public bool Owned
    {
        get; init;
    }
    public bool Available
    {
        get; init;
    }
    [JsonIgnore] public string Key => Id > 0 ? "b" + Id : "h" + Hash;
    [JsonIgnore] public string SetKey => Set > 0 ? "s" + Set : Path is not null ? "p" + Path : Key;
    // A set may contain charts for several key counts. A partial library entry
    // covers sibling difficulties of its mode only, while transfers group by set.
    [JsonIgnore] public string ModeKey => Keys > 0 ? $"{SetKey}@{Keys}" : SetKey;
    [JsonIgnore] public string Length => Seconds is double t ? $"{(int)t / 60}:{(int)t % 60:00}" : "—";
    [JsonIgnore] public string StarText => Stars is double s ? (Estimated ? "≈" : "") + s.ToString("0.00") : "—";
    public static string Val(double? n, string suffix = "") => n?.ToString("0.##") + (n == null ? "—" : suffix);
    public static string[] Patterns => "Stream Jumpstream Handstream Chordstream Jack Chordjack Speedjack Minijack Bracket Delay Technical Stamina Speed Vibro LN Hybrid Release Inverse Shield Anchor SV Reading Mixed".Split();
    public static readonly string[] FourPatterns =
        ["Jumpstream", "Handstream", "Stream", "Chordjack", "Jack", "Technical", "Stamina", "LN",
         "Quadstream", "Dumpstream", "Handjack", "LN Speed", "LN Technical", "LN Walls"];
    public static IEnumerable<string> Options(int keys) => keys == 4
        ? FourPatterns.Union(Patterns) : keys == 0 ? Patterns.Union(FourPatterns) : Patterns;
    public static string[] Quick(int keys) => keys == 4
        ? ["Stream", "Jumpstream", "Handstream", "Chordjack", "Jack", "Stamina", "LN"]
        : ["Stream", "Chordstream", "Jack", "Technical", "Stamina", "LN", "SV"];
    public static string Canon(string tag)
    {
        string t = tag.Trim().Split('/').Last().ToLowerInvariant().Replace(" ", "").Replace("-", "").Replace("_", "");
        return t switch
        {
            "tech" => "Technical",
            "quadstream" => "Quadstream",
            "dumpstream" => "Dumpstream",
            "handjack" => "Handjack",
            "lnspeed" => "LN Speed",
            "lntechnical" => "LN Technical",
            "lnwalls" => "LN Walls",
            "lnhybrid" => "Hybrid",
            "lnrelease" => "Release",
            "lninverse" => "Inverse",
            "lnshield" => "Shield",
            "lnanchor" => "Anchor",
            "longjack" or "jacks" => "Jack",
            "generichybrid" or "technicalhybrid" => "Hybrid",
            "mixedrice" => "Mixed",
            "lncoordination" or "lndensity" or "lnmixed" => "LN",
            "complexsv" or "highsv" or "lowsv" => "SV",
            _ => Patterns.FirstOrDefault(p => p.Equals(t, StringComparison.OrdinalIgnoreCase)) ?? tag.Trim()
        };
    }
}

public record RangePair(double? Min = null, double? Max = null)
{
    [JsonIgnore] public bool Active => Min != null || Max != null;
    public bool Allows(double? v) => !Active || v != null && (Min == null || v >= Min) && (Max == null || v <= Max);
}
public record Filter
{
    public string Query { get; set; } = "";
    public int Keys { get; set; } = 7;
    public RangePair Stars { get; set; } = new();
    public RangePair Bpm { get; set; } = new();
    public RangePair Seconds { get; set; } = new();
    public RangePair Od { get; set; } = new();
    public RangePair Ln { get; set; } = new();
    public RangePair Dan { get; set; } = new();
    public RangePair Strength { get; set; } = new();
    public string From { get; set; } = "";
    public string Until { get; set; } = "";
    public string[] Status { get; set; } = [];
    public string[] Include { get; set; } = [];
    public string[] Exclude { get; set; } = [];
    public bool RequireAll
    {
        get; set;
    }
    public string Role { get; set; } = "不限";
    public bool SkipOwned
    {
        get; set;
    }
    public bool ReadyOnly
    {
        get; set;
    }
    public bool Match(Chart c)
    {
        if (Keys > 0 && Keys != c.Keys || SkipOwned && c.Owned || ReadyOnly && !c.Available ||
           !Stars.Allows(c.Stars) || !Bpm.Allows(c.Bpm) || !Seconds.Allows(c.Seconds) || !Od.Allows(c.Od) ||
           !Ln.Allows(c.Ln) || !Dan.Allows(c.Dan) || Status.Length > 0 && !Status.Contains(c.Status))
            return false;
        if (From != "" && (c.Date == null || string.CompareOrdinal(c.Date, From) < 0) ||
           Until != "" && (c.Date == null || string.CompareOrdinal(c.Date, Until) > 0))
            return false;
        if (Query.Length > 0)
        {
            string s = $"{c.Title} {c.Artist} {c.Mapper} {c.Diff} {c.Id} {c.Set}";
            if (!Query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => s.Contains(w, StringComparison.OrdinalIgnoreCase)))
                return false;
        }
        if (Exclude.Length > 0 && (c.Tags.Length == 0 || c.Tags.Intersect(Exclude).Any()))
            return false;
        bool Has(string tag) => c.Tags.Contains(tag) && (Role == "不限" || c.Main != null && (Role == "主键型" ? c.Main == tag : c.Main != tag))
            && Strength.Allows(c.Strength.TryGetValue(tag, out var n) ? n : null);
        if (Include.Length == 0)
            return !Strength.Active || c.Tags.Any(Has);
        return RequireAll ? Include.All(Has) : Include.Any(Has);
    }
}
public record Preset(string Name, Filter Filter, int Random = 0)
{
    public static Preset ReadFile(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 1024 * 1024) throw new InvalidDataException("预设文件不能超过 1 MB");
        using var json = JsonDocument.Parse(file);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Filter", out var filter) ||
            filter.ValueKind != JsonValueKind.Object || !filter.TryGetProperty("Keys", out _))
            throw new InvalidDataException("请使用由「筛选预设」导出的 JSON 文件");
        var preset = root.Deserialize<Preset>(new JsonSerializerOptions { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow });
        static bool Valid(RangePair? range, double limit = 100000) => range != null &&
            !(range.Min < 0 || range.Max < 0 || range.Min > limit || range.Max > limit || range.Min > range.Max);
        static bool Date(string? value) => value == "" || DateOnly.TryParseExact(value, "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
        static bool Labels(string[]? values) => values != null && !values.Any(string.IsNullOrWhiteSpace);
        if (preset?.Filter is not { } f || string.IsNullOrWhiteSpace(preset.Name) || preset.Random < 0 ||
            f.Query == null || f.Keys is < 0 or > 18 || f.Role is not ("不限" or "主键型" or "次要键型") ||
            !Labels(f.Include) || !Labels(f.Exclude) || !Labels(f.Status) ||
            f.Status.Any(s => s is not ("Ranked" or "Loved" or "Qualified" or "Pending" or "Graveyard" or "Approved" or "WIP")) ||
            !Date(f.From) || !Date(f.Until) || f.Until != "" && string.CompareOrdinal(f.From, f.Until) > 0 ||
            !Valid(f.Stars) || !Valid(f.Bpm) || !Valid(f.Seconds) || !Valid(f.Od, 10) || !Valid(f.Dan) ||
            !Valid(f.Ln, 100) || !Valid(f.Strength, 100))
            throw new InvalidDataException("预设名称、数量或筛选条件无效");
        return preset with { Name = preset.Name.Trim() };
    }
    public static List<Preset> Defaults() => [
        new("7K 纵连练习",new(){Include=["Jack"],Stars=new(5,6)}),
        new("7K 多押练习",new(){Include=["Chordstream"],Stars=new(5,6.5)}),
        new("7K 耐力练习",new(){Include=["Stamina"],Seconds=new(180)}),
        new("7K 纯米练习",new(){Ln=new(null,Math.BitDecrement(5d))}),
        new("7K 长条练习",new(){Ln=new(Math.BitIncrement(50d))}),
        new("7K 综合练习",new(),100), ..FourDefaults()];
    public static Preset[] FourDefaults() => [
        new("4K 单押练习", new(){ Keys=4, Include=["Stream"] }),
        new("4K 双押练习", new(){ Keys=4, Include=["Jumpstream"] }),
        new("4K 三押练习", new(){ Keys=4, Include=["Handstream"] }),
        new("4K 纵连练习", new(){ Keys=4, Include=["Jack"], Stars=new(4,5.5) }),
        new("4K 多押纵连", new(){ Keys=4, Include=["Chordjack"] }),
        new("4K 技术练习", new(){ Keys=4, Include=["Technical"] }),
        new("4K 耐力练习", new(){ Keys=4, Include=["Stamina"], Seconds=new(180) }),
        new("4K 纯米练习", new(){ Keys=4, Ln=new(null,Math.BitDecrement(5d)) }),
        new("4K 长条练习", new(){ Keys=4, Ln=new(Math.BitIncrement(50d)) }),
        new("4K 综合练习", new(){ Keys=4 }, 100)];
    public static List<Preset> Load(Store store)
    {
        var saved = store.Read<List<Preset>?>("presets", null);
        if (saved == null) return Defaults();
        if (!store.Read("four-presets-v1", false))
            saved.AddRange(FourDefaults().Where(p => !saved.Any(old => old.Name == p.Name)));
        return saved;
    }
}
[JsonConverter(typeof(JsonStringEnumConverter<ChartRoute>))]
public enum ChartRoute { SayoOnly, OfficialOnly, OfficialFirst, SayoFirst }

[JsonConverter(typeof(JsonStringEnumConverter<CloseAction>))]
public enum CloseAction { Ask, MinimizeToTray, Exit }

public record Appearance(bool LightMode = false, string Accent = Appearance.DefaultAccent, bool ReduceMotion = false)
{
    public const string DefaultAccent = "#FF7889";
}

public record Settings
{
    public Appearance Appearance { get; set; } = new();
    public string[] HiddenSidebar { get; set; } = [];
    public static string[] DefaultPrimarySidebar => ["filters", "queue", "favorites", "accuracy", "replay", "tracker"];
    public string[] PrimarySidebar { get; set; } = DefaultPrimarySidebar;
    public int PreferredKeys { get; set; } = 7;
    public string Game { get; set; } = "";
    public string DataFolder { get; set; } = "";
    public string Library { get; set; } = "";
    public RemoteLibrary Remote { get; set; } = new();
    public bool SayoEnabled { get; set; }
    // A 1.5 profile opted in to SayoBot alone. Never expand it on load.
    public ChartRoute ChartSource { get; set; } = ChartRoute.SayoOnly;
    public PackPlan? LastPack { get; set; }
    public string SayoMusic { get; set; } = "";
    public string Inbox { get; set; } = "";
    public string OwnedFolder { get; set; } = "";
    public string Destination { get; set; } = "";
    public bool AutoImport
    {
        get; set;
    }
    public bool ImportAfterDownloads { get; set; }
    public const int MaxDownloads = 6;
    public int ConcurrentDownloads { get; set => field = Math.Clamp(value, 1, MaxDownloads); } = 3;
    public bool AutoScan { get; set; } = true;
    public CloseAction OnClose { get; set; } = CloseAction.Ask;
    public bool CheckUpdates { get; set; } = true;
    public bool Cleanup { get; set; } = true;
    public bool DeleteImportedPacks { get; set; } = true;
    public bool Covers { get; set; } = true;
    public bool PrefetchTracker { get; set; } = true;
    public bool PrefetchTrackerOnStartup { get; set; }
    public string Source { get; set; } = "公开目录";
    public string Secret { get; set; } = "";
    public void Detect()
    {
        Appearance ??= new();
        HiddenSidebar ??= [];
        PrimarySidebar ??= DefaultPrimarySidebar;
        if (Game == "")
            Game = new[] { "current/osu!.exe", "osu!.exe" }.Select(p => Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "osulazer", p))).FirstOrDefault(File.Exists) ?? "";
        if (DataFolder == "")
            DataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "osu");
        if (Destination == "")
            Destination = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Mania Downloader");
    }
    public string Token() => Secret == "" ? "" : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Secret), null, DataProtectionScope.CurrentUser));
    public void SetToken(string s) => Secret = s == "" ? "" : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), null, DataProtectionScope.CurrentUser));
}

public class Store
{
    public readonly string Root;
    readonly string connection;
    public Store(string root, bool readOnly = false)
    {
        if (readOnly)
        {
            Root = root;
            connection = new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(root, "mania.sqlite"), Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString();
            return;
        }
        Root = root;
        Directory.CreateDirectory(root);
        connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(root, "mania.sqlite") }.ToString();
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE IF NOT EXISTS data(k TEXT PRIMARY KEY, v TEXT NOT NULL);";
        cmd.ExecuteNonQuery();
    }
    internal SqliteConnection Open()
    {
        var db = new SqliteConnection(connection);
        db.Open();
        return db;
    }
    public T Read<T>(string key, T fallback)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT v FROM data WHERE k=$k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() is string v ? JsonSerializer.Deserialize<T>(v) ?? fallback : fallback;
    }
    public void Save<T>(string key, T value)
    {
        var json = JsonSerializer.Serialize(value);
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO data VALUES($k,$v)";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", json);
        cmd.ExecuteNonQuery();
    }
    public Settings LoadSettings()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "defaults.json");
        var s = Read("settings", File.Exists(path) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new() : new Settings());
        s.PreferredKeys = Read("preferred-keys", s.PreferredKeys) == 4 ? 4 : 7;
        s.Detect();
        return s;
    }
}
