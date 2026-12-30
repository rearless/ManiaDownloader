namespace Mania;

public partial class TrackerCatalog
{
    // A short read may end in a string, a multibyte character or a difficulty.
    // Only complete set objects from a recognizable first page are displayable.
    // The full body is always parsed and validated separately before committing.
    internal static List<Chart> ReadPrefix(ReadOnlySpan<byte> data)
    {
        try
        {
            var reader = new Utf8JsonReader(data, isFinalBlock: false, state: default);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return [];
            int page = 0, size = 0, total = 0;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString();
                if (!reader.Read()) return [];
                if (name == "sets")
                {
                    if (reader.TokenType != JsonTokenType.StartArray || page != 1 ||
                        size != TrackerPages.BatchSize || total < 1) return [];
                    var sets = new HashSet<int>();
                    var maps = new List<Chart>();
                    while (sets.Count < Math.Min(total, size) && reader.Read())
                    {
                        if (reader.TokenType != JsonTokenType.StartObject) return [];
                        if (!JsonDocument.TryParseValue(ref reader, out var set)) break;
                        using (set)
                        {
                            int id = set.RootElement.Id("beatmapsetId");
                            if (id <= 0 || !sets.Add(id)) return [];
                            ParseSet(set.RootElement, maps);
                        }
                    }
                    return maps.Any(c => c.Id <= 0) || maps.DistinctBy(c => c.Id).Count() != maps.Count ? [] : maps;
                }
                if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value))
                {
                    if (name == "page") page = value;
                    if (name == "pageSize") size = value;
                    if (name == "total") total = value;
                }
                if (!reader.TrySkip()) return [];
            }
        }
        // Invalid JSON or invalid UTF-8 is handled by the full response parser.
        catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        return [];
    }
}
