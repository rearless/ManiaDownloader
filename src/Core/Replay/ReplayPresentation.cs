namespace Mania;

internal enum ReplayLayout { Classic, Modern, Analysis, Track, Immersive }
internal enum VideoEncoder { Auto, NVENC, QSV, AMF, CPU }

internal sealed record ReplayPresentation
{
    public ReplayLayout Layout { get; init; } = ReplayLayout.Immersive;
    public bool Scenes { get; init; } = true;
    public bool Standings { get; init; }
    public bool Meter { get; init; } = true;
    public bool Hitsounds { get; init; } = true;
    public int Brightness { get; init; } = -1;
    public int AudioDelay { get; init; }
    public VideoEncoder Encoder { get; init; } = VideoEncoder.Auto;
    public int Mbps { get; init; }
    internal bool Game => Layout is ReplayLayout.Classic or ReplayLayout.Modern or ReplayLayout.Immersive;
    internal double Start(ReplayTimeline t) => Game && Scenes ? 0 : t.Intro;
    internal double Length(ReplayTimeline t) => Game && Scenes ? t.Duration : t.GameplayLength;
}
