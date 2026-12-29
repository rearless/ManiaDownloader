namespace Mania;

public sealed record ReplayHeader(string Md5, string Player, int Score, int Combo, int[] Counts, int Mods, long Ticks);
internal readonly record struct KeyState(int Time, int Mask);

internal sealed record Osr(ReplayHeader Header, KeyState[] Frames, string[] Mods, double Rate, bool Pitch, bool Lazer, int? Seed, bool Rewound)
{
    // Only an explicit failure with a known full map size may shorten a replay.
    internal int? FailedMapJudgements { get; init; }
    const int MiB = 1024 * 1024;
    static string ReadText(BinaryReader reader, int limit = 4096)
    {
        int tag = reader.ReadByte();
        if (tag == 0) return "";
        if (tag != 11) throw new InvalidDataException("回放字符串标记无效");
        int size = reader.Read7BitEncodedInt();
        if (size < 0 || size > limit || size > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException("回放字段长度无效");
        return Encoding.UTF8.GetString(reader.ReadBytes(size));
    }

    internal static ReplayHeader HeaderOnly(BinaryReader r)
    {
        if (r.ReadByte() != 3) throw new InvalidDataException("仅支持 osu!mania 回放");
        r.ReadInt32(); // client version
        string md5 = ReadText(r, 32).ToLowerInvariant();
        if (md5.Length != 32 || !md5.All(Uri.IsHexDigit)) throw new InvalidDataException("回放缺少有效的谱面 MD5");
        string player = ReadText(r, 512);
        ReadText(r);
        int great = r.ReadUInt16(), ok = r.ReadUInt16(), meh = r.ReadUInt16();
        int[] counts = [r.ReadUInt16(), great, r.ReadUInt16(), ok, meh, r.ReadUInt16()];
        int score = r.ReadInt32(), combo = r.ReadUInt16();
        r.ReadBoolean();
        int mods = r.ReadInt32();
        ReadText(r, 4 * MiB);
        return new(md5, player, score, combo, counts, mods, r.ReadInt64());
    }

    sealed class LimitedOutput(int limit, CancellationToken ct) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            ct.ThrowIfCancellationRequested();
            if (Position + count > limit) throw new InvalidDataException("回放解压后过大");
            base.Write(buffer, offset, count);
        }
    }

    static string Decode(BinaryReader r, int count, int limit, CancellationToken ct)
    {
        if (count < 18 || count > 16 * MiB || count > r.BaseStream.Length - r.BaseStream.Position)
            throw new InvalidDataException("回放数据缺失或长度无效");
        var properties = r.ReadBytes(5);
        long length = r.ReadInt64();
        if (length < -1 || length > limit || BitConverter.ToUInt32(properties, 1) > 16 * MiB
            || properties[0] >= 225 || properties[0] % 9 + properties[0] / 9 % 5 > 8)
            throw new InvalidDataException("回放压缩参数超限");
        using var input = new MemoryStream(r.ReadBytes(count - 13), writable: false);
        using var output = new LimitedOutput(limit, ct);
        var decoder = new SevenZip.Compression.LZMA.Decoder();
        decoder.SetDecoderProperties(properties);
        decoder.Code(input, output, input.Length, length, null);
        if (length >= 0 && output.Length != length) throw new InvalidDataException("回放数据不完整");
        return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
    }

    static readonly (int Bit, string Name)[] LegacyMods =
    [
        (0,"NF"), (1,"EZ"), (3,"HD"), (4,"HR"), (5,"SD"), (6,"DT"), (8,"HT"), (9,"NC"),
        (10,"FL"), (11,"AT"), (14,"PF"), (20,"FI"), (21,"RD"), (24,"DS"), (29,"V2"), (30,"MR")
    ];

    internal static Osr Load(string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var r = new BinaryReader(File.OpenRead(path));
        var header = HeaderOnly(r);
        string raw = Decode(r, r.ReadInt32(), 48 * MiB, ct);
        int time = 0, previous = 0;
        bool rewound = false;
        int? seed = null;
        List<KeyState> frames = [];
        Span<Range> parts = stackalloc Range[4];
        foreach (var range in raw.AsSpan().Split(','))
        {
            var frame = raw.AsSpan(range).Trim();
            if (frame.IsEmpty) continue;
            if (frame.Split(parts, '|') != 4 || !int.TryParse(frame[parts[0]], out int delta))
                throw new InvalidDataException("回放帧格式无效");
            if (delta == -12345)
            {
                if (int.TryParse(frame[parts[3]], out int s)) seed = s;
                continue;
            }
            time = checked(time + delta);
            if (time is < -86400000 or > 86400000) throw new InvalidDataException("回放时间超限");
            // mania stores the pressed lanes in X. Ignore the stable prelude but keep its delta.
            if (frame[parts[2]].SequenceEqual("-500") && frames.Count == 0) continue;
            if (!double.TryParse(frame[parts[1]], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                || !double.IsFinite(x) || x < 0 || x > 65535 || x != (int)x)
                throw new InvalidDataException("回放按键数据无效");
            if (frames.Count > 0 && time < frames[^1].Time)
            {
                // A backward clock jump supersedes the first take of the overlapping interval.
                rewound = true;
                while (frames.Count > 0 && frames[^1].Time >= time) frames.RemoveAt(frames.Count - 1);
                previous = frames.Count > 0 ? frames[^1].Mask : 0;
            }
            if ((int)x == previous) continue;
            if (frames.Count >= 1_000_000) throw new InvalidDataException("回放帧数超限");
            frames.Add(new(time, previous = (int)x));
        }
        if (frames.Count == 0) throw new InvalidDataException("回放没有按键记录");
        var mods = LegacyMods.Where(m => (header.Mods & (1 << m.Bit)) != 0).Select(m => m.Name).ToList();
        if (mods.Contains("NC")) mods.Remove("DT");
        bool lazer = false, pitch = false;
        int? failedMapJudgements = null;
        double? speed = null;
        if (r.BaseStream.Length - r.BaseStream.Position >= 12)
        {
            r.ReadInt64(); // score ID
            int size = r.ReadInt32();
            if (size > 0)
            {
                using var json = JsonDocument.Parse(Decode(r, size, 2 * MiB, ct));
                lazer = true;
                if (json.RootElement.TryGetProperty("rank", out var rank) && rank.ValueKind == JsonValueKind.String &&
                    rank.ValueEquals("F") && json.RootElement.TryGetProperty("maximum_statistics", out var maximum) &&
                    maximum.ValueKind == JsonValueKind.Object && maximum.TryGetProperty("perfect", out var perfect) &&
                    perfect.ValueKind == JsonValueKind.Number && perfect.TryGetInt32(out int count) && count > 0)
                    failedMapJudgements = count;
                if (json.RootElement.TryGetProperty("mods", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    mods.Clear();
                    seed = null;
                    foreach (var mod in list.EnumerateArray())
                    {
                        string name = mod.GetProperty("acronym").GetString() ?? "";
                        mods.Add(name);
                        if (!mod.TryGetProperty("settings", out var config) || config.ValueKind != JsonValueKind.Object) continue;
                        if (name == "RD" && config.TryGetProperty("seed", out var value)) seed = value.GetInt32();
                        if (name is "DT" or "NC" or "HT" or "DC")
                        {
                            if (config.TryGetProperty("speed_change", out var rate)) speed = rate.GetDouble();
                            pitch = config.TryGetProperty("adjust_pitch", out var prop) && prop.ValueKind == JsonValueKind.True;
                        }
                    }
                }
            }
        }
        speed ??= mods.Any(m => m is "DT" or "NC") ? 1.5 : mods.Any(m => m is "HT" or "DC") ? .75 : 1;
        if (speed is < .5 or > 2 || mods.Any(m => m is "WU" or "WD" or "AS" or "DS" or "CO" or "HO" or "IN"))
            throw new InvalidDataException("暂不支持该变速或改谱模组");
        return new(header, frames.ToArray(), mods.ToArray(), speed.Value, pitch || mods.Contains("NC") || mods.Contains("DC"), lazer, seed, rewound)
            { FailedMapJudgements = failedMapJudgements };
    }

    internal int[] Columns(int keys)
    {
        int[] columns = Enumerable.Range(0, keys).ToArray();
        foreach (string mod in Mods)
        {
            if (mod == "MR") columns = columns.Select(c => keys - 1 - c).ToArray();
            if (mod != "RD") continue;
            if (Seed is not int seed || !Lazer && Mods.Contains("MR"))
                throw new InvalidDataException("缺少可靠的随机列顺序，无法还原这条回放");
            var random = new Random(seed);
            int[] shuffled = Enumerable.Range(0, keys).ToArray();
            if (Lazer) shuffled = shuffled.OrderBy(_ => random.Next()).ToArray();
            else
            {
                var used = new HashSet<int>();
                for (int i = 0; i < keys; i++)
                    do shuffled[i] = random.Next(keys); while (!used.Add(shuffled[i]));
            }
            columns = columns.Select(c => shuffled[c]).ToArray();
        }
        return columns;
    }
}
