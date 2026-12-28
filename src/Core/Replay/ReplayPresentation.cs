namespace Mania;

internal enum ReplayLayout { Classic, Modern, Analysis, Track, Immersive }
internal enum VideoEncoder { Auto, NVENC, QSV, AMF, CPU }
internal enum ReplayAccuracy { Auto, Stable, Lazer }

internal sealed record ReplayPresentation
{
    public ReplayLayout Layout { get; init; } = ReplayLayout.Immersive;
    public ReplayAccuracy Accuracy { get; init; }
    public bool Scenes { get; init; } = true;
    public bool Standings { get; init; }
    public bool Meter { get; init; } = true;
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
    internal bool Valid => Enum.IsDefined(Layout) && Enum.IsDefined(Encoder) && Enum.IsDefined(Accuracy) &&
        MusicVolume is >= 0 and <= 100 && HitVolume is >= 0 and <= 100 && AudioDelay is >= -1000 and <= 1000 &&
        Mbps is >= 0 and <= 200 && Brightness is >= -1 and <= 100 && ScrollSpeed is 0 or >= 1 and <= 40 &&
        LaneTransparency is >= 0 and <= 100 && HudTransparency is >= 0 and <= 100 &&
        ComboTransparency is >= 0 and <= 100 && JudgementTransparency is >= 0 and <= 100;
    internal bool Game => Layout is ReplayLayout.Classic or ReplayLayout.Modern or ReplayLayout.Immersive;
    internal double Start(ReplayTimeline t) => Game && Scenes ? 0 : t.Intro;
    internal double Length(ReplayTimeline t) => Game && Scenes ? t.Duration : t.GameplayLength;
}
