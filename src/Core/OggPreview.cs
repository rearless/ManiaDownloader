using System.Buffers.Binary;
using Concentus;
using Concentus.Oggfile;
using Concentus.Structs;
using NVorbis;

namespace Mania;

// Decode only the preview window. Both decoders work without system codecs or a native Opus DLL.
internal static class OggPreview
{
    static OggPreview() => OpusCodecFactory.AttemptToUseNativeLibrary = false;

    internal static string Decode(Stream input, int milliseconds, CancellationToken token) =>
        PreviewAudio.Save(".wav", output =>
        {
            try
            {
                Span<byte> header = stackalloc byte[27];
                input.ReadExactly(header);
                if (!header.StartsWith("OggS\0"u8) || header[26] == 0) throw new InvalidDataException();
                input.Position += header[26]; // Skip the segment table to the identification packet.
                Span<byte> packet = stackalloc byte[19];
                input.ReadExactly(packet);
                input.Position = 0;
                output.Position = 44;
                int channels, rate;
                if (packet.StartsWith("\u0001vorbis"u8))
                {
                    channels = packet[11];
                    rate = BinaryPrimitives.ReadInt32LittleEndian(packet[12..]);
                    if (channels is < 1 or > 2 || rate is < 8000 or > 192000) throw new InvalidDataException();
                    using var reader = new VorbisReader(input, closeOnDispose: false);
                    if (reader.Channels != channels || reader.SampleRate != rate) throw new InvalidDataException();
                    Vorbis(reader, output, milliseconds, token);
                }
                else if (packet.StartsWith("OpusHead"u8))
                {
                    channels = packet[9];
                    rate = 48000;
                    if (channels is < 1 or > 2 || packet[18] != 0) throw new InvalidDataException();
                    Opus(input, output, milliseconds, packet, token);
                }
                else throw new InvalidDataException();
                int size = checked((int)output.Position - 44);
                if (size == 0) throw new InvalidDataException();
                output.Position = 0;
                using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
                writer.Write("RIFF"u8); writer.Write(36 + size); writer.Write("WAVEfmt "u8);
                writer.Write(16); writer.Write((short)1); writer.Write((short)channels);
                writer.Write(rate); writer.Write(rate * channels * 2);
                writer.Write((short)(channels * 2)); writer.Write((short)16);
                writer.Write("data"u8); writer.Write(size);
            }
            catch (Exception e) when (e is EndOfStreamException or not (OperationCanceledException or OutOfMemoryException or IOException or UnauthorizedAccessException))
            {
                throw new InvalidDataException("无法解码 OGG 试听片段，音频损坏或编码不受支持", e);
            }
        }, token);

    static void Vorbis(VorbisReader reader, Stream output, int milliseconds, CancellationToken token)
    {
        var start = PreviewAudio.Offset(milliseconds, reader.TotalTime);
        if (start > TimeSpan.Zero) reader.SeekTo(start);
        int remaining = (int)(PreviewAudio.Limit.TotalSeconds * reader.SampleRate) * reader.Channels;
        var samples = new float[8192];
        var pcm = new short[samples.Length];
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            int count = reader.ReadSamples(samples, 0, Math.Min(samples.Length, remaining));
            if (count == 0) break;
            for (int i = 0; i < count; i++)
                pcm[i] = (short)Math.Clamp(samples[i] * 32768f, short.MinValue, short.MaxValue);
            output.Write(MemoryMarshal.AsBytes(pcm.AsSpan(0, count)));
            remaining -= count;
        }
    }

    static void Opus(Stream input, Stream output, int milliseconds, ReadOnlySpan<byte> header, CancellationToken token)
    {
        const int rate = 48000;
        int channels = header[9];
        int preSkip = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
        using var decoder = OpusCodecFactory.CreateDecoder(rate, channels);
        decoder.Gain = BinaryPrimitives.ReadInt16LittleEndian(header[16..]);
        var reader = new OpusOggReadStream(decoder, input);
        try
        {
            // Ogg Opus uses a 48 kHz timeline including encoder delay. The last page trims end padding.
            var duration = TimeSpan.FromSeconds((reader.GranuleCount - preSkip) / (double)rate);
            long start = preSkip + (long)Math.Round(PreviewAudio.Offset(milliseconds, duration).TotalSeconds * rate);
            long end = Math.Min(reader.GranuleCount, start + (long)PreviewAudio.Limit.TotalSeconds * rate);
            long position = 0;
            var pcm = new short[5760 * channels]; // Max Opus packet duration is 120 ms.
            while (position < end && reader.HasNextPacket)
            {
                token.ThrowIfCancellationRequested();
                var packet = reader.ReadNextRawPacket();
                if (packet == null) throw new InvalidDataException();
                int count = OpusPacketInfo.GetNumSamples(packet, rate);
                if (count is <= 0 or > 5760) throw new InvalidDataException();
                // For local songs skip packets before the 80 ms decoder pre-roll.
                if (position + count > start - 3840)
                {
                    if (decoder.Decode(packet, pcm, count, false) != count) throw new InvalidDataException();
                    int skip = (int)Math.Clamp(start - position, 0, count);
                    int take = (int)Math.Min(end - position, count) - skip;
                    if (take > 0) output.Write(MemoryMarshal.AsBytes(pcm.AsSpan(skip * channels, take * channels)));
                }
                position += count;
            }
            if (position < end || reader.LastError != null) throw new InvalidDataException();
        }
        finally { reader.Close(); }
    }
}
