namespace Mania;

internal static partial class ReplayVideo
{
    // Only mix a local sample from the selected skin. One mono stream is shared
    // between preview and export. Music offset must never move the key sounds.
    internal static async Task<string?> PrepareHits(string exe, ReplayTimeline t, byte[] sample, CancellationToken ct)
    {
        if (t.Duration > 7200000) return null;
        string raw = ReplaySource.TempPath(".s16"), output = ReplaySource.TempPath(".wav");
        try
        {
            await Run(exe, ["-protocol_whitelist", "pipe", "-format_whitelist", "wav,ogg,mp3", "-i", "pipe:0",
                "-vn", "-map", "0:a:0", "-ac", "1", "-ar", "44100", "-t", "0.35", "-f", "s16le", raw],
                s => s.Write(sample), ct).ConfigureAwait(false);
            short[] hit = MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(raw)).ToArray();
            if (hit.Length == 0 || !hit.Any(s => s != 0)) return null;
            int frames = (int)Math.Ceiling(t.Duration * 44.1);
            using var writer = new BinaryWriter(new FileStream(output, FileMode.CreateNew, FileAccess.Write));
            writer.Write("RIFF"u8); writer.Write(36 + frames * 2); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(44100); writer.Write(88200);
            writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(frames * 2);
            const int chunk = 32768;
            short[] buffer = new short[chunk + hit.Length];
            int index = 0;
            for (int pos = 0; pos < frames; pos += chunk)
            {
                ct.ThrowIfCancellationRequested();
                int previous = -1;
                while (index < t.Strikes.Length)
                {
                    var strike = t.Strikes[index];
                    int at = (int)Math.Round((strike.Time - t.Start) / t.Rate * 44.1) - pos;
                    if (at >= chunk) break;
                    index++;
                    // Simultaneous chords share a transient to avoid clipping.
                    if (strike.Error == null || at < 0 || at == previous) continue;
                    previous = at;
                    for (int j = 0; j < hit.Length; j++)
                        buffer[at + j] = (short)Math.Clamp(buffer[at + j] + hit[j] / 3, short.MinValue, short.MaxValue);
                }
                writer.Write(MemoryMarshal.AsBytes(buffer.AsSpan(0, Math.Min(frames - pos, chunk))));
                Array.Copy(buffer, chunk, buffer, 0, hit.Length);
                Array.Clear(buffer, hit.Length, chunk);
            }
            return output;
        }
        catch { ReplaySource.RemoveTemp(output); throw; }
        finally { ReplaySource.RemoveTemp(raw); }
    }
}
