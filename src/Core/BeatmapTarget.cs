namespace Mania;

// A set link can also pin one difficulty. Plain numbers always identify sets.
internal readonly record struct BeatmapTarget(int SetId, int MapId = 0)
{
    public static BeatmapTarget? Parse(string input)
    {
        static int Id(string text) =>
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int id) && id > 0
                ? id : throw new FormatException("请检查 SID 或谱面链接中的数字 ID。");

        string query = input.Trim();
        if (query.Length == 0) return null;
        if (query.All(char.IsAsciiDigit)) return new(Id(query));
        if (query.StartsWith("sid:", StringComparison.OrdinalIgnoreCase) ||
            query.StartsWith("sid：", StringComparison.OrdinalIgnoreCase) ||
            query.StartsWith("sid=", StringComparison.OrdinalIgnoreCase))
            return new(Id(query[4..].Trim()));

        if (query.StartsWith("osu.ppy.sh/", StringComparison.OrdinalIgnoreCase) ||
            query.StartsWith("old.ppy.sh/", StringComparison.OrdinalIgnoreCase))
            query = "https://" + query;
        if (!Uri.TryCreate(query, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "osu"))
            return null;

        const string invalidLink = "请粘贴 osu! 官网的谱面组或难度链接。";
        string[] path = uri.AbsolutePath.Trim('/').Split('/');
        if (uri.Scheme == "osu") path = [uri.Host, .. path];
        else if (uri.Host is not ("osu.ppy.sh" or "old.ppy.sh")) throw new FormatException(invalidLink);

        if (path is ["beatmaps" or "b", var map]) return new(0, Id(map));
        if (path is not (["beatmapsets" or "s" or "d", _] or ["beatmapsets", _, "download"]))
            throw new FormatException(invalidLink);

        int set = Id(path[1]);
        string[] fragment = uri.Fragment.TrimStart('#').Split('?')[0].TrimEnd('/').Split('/');
        return fragment switch
        {
            ["" or "mania" or "osu" or "taiko" or "fruits"] => new(set),
            ["mania" or "osu" or "taiko" or "fruits", var diff] => new(set, Id(diff)),
            _ => throw new FormatException(invalidLink)
        };
    }
}
