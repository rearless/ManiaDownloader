namespace Mania;

// The two rules weight the same judgements differently. Neither re-judges a hold.
internal readonly record struct ManiaAccuracy(int Max, int Great, int Good, int Ok, int Meh, int Miss)
{
    const double StableMax = 300, LazerMax = 305;

    internal long Total => (long)Max + Great + Good + Ok + Meh + Miss;
    internal double Stable => Calculate(StableMax);
    internal double Lazer => Calculate(LazerMax);

    // Replays start at 100%. The calculator waits for at least one judgement.
    double Calculate(double perfect) => Total == 0 ? 1 :
        (perfect * Max + 300d * Great + 200d * Good + 100d * Ok + 50d * Meh) / (perfect * Total);

    // 305 * lazer = 300 * stable + 5 * (MAX / total), with MAX / total in [0, lazer].
    internal static (double Min, double Max) StableRange(double lazer) =>
        (lazer, Math.Min(1, lazer * LazerMax / StableMax));
}
