namespace Mania;

internal static class LocalAudio
{
    internal static string? Decoder(string extension) =>
        extension is ".ogg" or ".opus" or ".flac" or ".m4a" ? ReplayVideo.Locate() : null;

    // WPF needs a suffix for lazer's hash-named files. The caller owns only this temporary file.
    internal static async Task<string> Prepare(string path, string extension, string? decoder, CancellationToken token,
        TimeSpan start = default, TimeSpan? length = null)
    {
        token.ThrowIfCancellationRequested();
        string file = ReplaySource.TempPath(decoder == null ? extension : ".wav");
        try
        {
            if (decoder != null)
                await ReplayVideo.DecodeAudio(decoder, path, start, length, file, token).ConfigureAwait(false);
            else
            {
                using var input = File.OpenRead(path);
                if (input.Length is <= 0 or > 256 * 1024 * 1024) throw new InvalidDataException("音频大小无效");
                using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
                await input.CopyToAsync(output, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            return file;
        }
        catch { ReplaySource.RemoveTemp(file); throw; }
    }
}
