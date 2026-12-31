using System.Collections.Immutable;

namespace Mania;

// The numeric layout values are part of the original saved preferences.
internal enum ReplayLayout { Classic, Modern, Analysis, Track, Immersive }
internal enum VideoEncoder { Auto, NVENC, QSV, AMF, CPU }
internal enum ReplayAccuracy { Auto, Stable, Lazer }
internal enum ReplayCountStyle { List, Grid, RollingGrid }

[Flags]
internal enum ReplayPart
{
    None = 0,
    Background = 1 << 0, Lanes = 1 << 1, Keys = 1 << 2, Line = 1 << 3,
    Lights = 1 << 4, Edges = 1 << 5, Notes = 1 << 6,
    Score = 1 << 7, Accuracy = 1 << 8, Progress = 1 << 9, Health = 1 << 10,
    Counts = 1 << 11, Combo = 1 << 12, Judgement = 1 << 13, Meter = 1 << 14,
    Standings = 1 << 15, Song = 1 << 16, Mods = 1 << 17, Player = 1 << 18, Rules = 1 << 19,
    Record = 1 << 20, Offsets = 1 << 21, Density = 1 << 22,
    Intro = 1 << 23, Results = 1 << 24,

    Track = Lanes | Keys | Line | Lights | Edges | Notes,
    Analysis = Record | Offsets | Density,
    Hud = Score | Accuracy | Progress | Health | Counts | Meter | Standings | Song | Mods | Player | Rules | Analysis,
    Scenes = Intro | Results,
    Default = Background | Track | Score | Accuracy | Progress | Counts | Combo | Judgement | Meter | Scenes,
    All = Default | Hud
}

// Centers are in the renderer's 1280 x 720 coordinate system. Scale is relative to automatic sizing.
internal readonly record struct ReplayPlacement(float X, float Y, float Scale)
{
    internal bool Valid => X is >= 0 and <= 1280 && Y is >= 0 and <= 720 && Scale is >= .25f and <= 5;
}

internal sealed record ReplayPresentation
{
    // Read legacy JSON in any property order. Once saved only the actual selection is written.
    public ReplayLayout Layout { private get; init; } = ReplayLayout.Immersive;
    public bool Scenes { private get; init; } = true;
    public bool Standings { private get; init; }
    public bool Meter { private get; init; } = true;
    readonly ReplayPart? parts;
    readonly bool? barNotes;
    public ReplayPart Parts { get => parts ?? LegacyParts(); init => parts = value; }
    public bool BarNotes { get => barNotes ?? Layout == ReplayLayout.Classic; init => barNotes = value; }
    public ImmutableDictionary<ReplayPart, ReplayPlacement> Positions { get; init; } = ImmutableDictionary<ReplayPart, ReplayPlacement>.Empty;
    public ReplayAccuracy Accuracy { get; init; }
    public ReplayCountStyle CountStyle { get; init; }
    public bool Hitsounds { get; init; } = true;
    public int MusicVolume { get; init; } = 100;
    public int HitVolume { get; init; } = 100;
    public int Brightness { get; init; } = -1;
    public int LaneTransparency { get; init; }
    public int HudTransparency { get; init; }
    public int ComboTransparency { get; init; }
    public int JudgementTransparency { get; init; }
    public double ScrollSpeed { get; init; }
    public int AudioDelay { get; init; }
    public VideoEncoder Encoder { get; init; } = VideoEncoder.Auto;
    public int Mbps { get; init; }
    internal bool Valid => Enum.IsDefined(Layout) && (Parts & ~ReplayPart.All) == 0 &&
        Positions != null && Positions.All(p => p.Value.Valid && (p.Key == ReplayPart.Track ||
            int.IsPow2((int)p.Key) && (p.Key & (ReplayPart.All & ~ReplayPart.Track)) != 0)) &&
        Enum.IsDefined(Encoder) && Enum.IsDefined(Accuracy) && Enum.IsDefined(CountStyle) &&
        MusicVolume is >= 0 and <= 100 && HitVolume is >= 0 and <= 100 && AudioDelay is >= -1000 and <= 1000 &&
        Mbps is >= 0 and <= 200 && Brightness is >= -1 and <= 100 && ScrollSpeed is 0 or >= 1 and <= 40 &&
        LaneTransparency is >= 0 and <= 100 && HudTransparency is >= 0 and <= 100 &&
        ComboTransparency is >= 0 and <= 100 && JudgementTransparency is >= 0 and <= 100;

    ReplayPart LegacyParts()
    {
        if (Layout == ReplayLayout.Track) return ReplayPart.Track;
        if (Layout == ReplayLayout.Analysis)
            return ReplayPart.Track | ReplayPart.Analysis | ReplayPart.Song | ReplayPart.Mods | ReplayPart.Player;
        var result = ReplayPart.Default;
        if (Layout is ReplayLayout.Classic or ReplayLayout.Modern)
            result |= ReplayPart.Song | ReplayPart.Mods | ReplayPart.Player | ReplayPart.Health | ReplayPart.Rules;
        if (!Scenes) result &= ~ReplayPart.Scenes;
        if (!Meter) result &= ~ReplayPart.Meter;
        if (Standings) result |= ReplayPart.Standings;
        return result;
    }

    internal bool Shows(ReplayPart part) => (Parts & part) != 0;
    internal double Start(ReplayTimeline t) => Shows(ReplayPart.Intro) ? 0 : t.Intro;
    internal double Length(ReplayTimeline t) => t.Duration - Start(t) - (Shows(ReplayPart.Results) ? 0 : t.Outro);
}
