using Mania;
using System.IO;
using System.Text;
using System.IO.Compression;
using System.Diagnostics;

var root = Path.Combine(Path.GetTempPath(), "Mania-test-" + Guid.NewGuid().ToString("N"));
var store = new Store(root);
int count = 0;
void Check(bool test, string label)
{
    if (!test)
        throw new Exception("FAILED " + label);
    Console.WriteLine($"PASS {++count}  {label}");
}
await Suite.Run(store, Check);
if (args.Contains("--live"))
{
    var settings = new Settings();
    settings.Detect();
    Console.WriteLine("lazer detected " + File.Exists(settings.Game));
    var sw = Stopwatch.StartNew();
    var idx = LibraryIndex.Scan(settings, store, _ => { }, default);
    Console.WriteLine($"scan {sw.Elapsed.TotalSeconds:0.00}s, maps {idx.Maps.Count} 7K {idx.Maps.Count(c => c.Keys == 7)}, community {idx.Community.Count}, dates {idx.Dates.Count}, errors {idx.Skipped} {idx.Warning}");
    Check(idx.Maps.Count > 0 && idx.Maps.All(idx.Has), "real local mania ownership");
    Check(idx.Community.Count > 0, "cache read only");
    Console.WriteLine(string.Join(", ", idx.Maps.Where(c => c.Keys == 7).SelectMany(c => c.Tags).GroupBy(t => t).OrderByDescending(t => t.Count()).Select(t => t.Key + " " + t.Count())));
    var f = new Filter { Stars = new(5, 6.5), Bpm = new(160, 220), Status = ["Ranked", "Loved"] };
    var b = await new DirectCatalog().Page(f, 0, default);
    var results = b.Maps.Select(idx.Enrich).Where(f.Match).ToList();
    Console.WriteLine($"direct results {results.Count}  tagged {results.Count(c => c.Tags.Length > 0)}  LN {results.Count(c => c.Ln != null)}");
    Check(results.Count > 0 && results.All(c => c.Keys == 7 && c.Id > 0 && c.Set > 0), "live search 7k + stars + bpm");
    var precise = f with { Status = [], Role = "主键型", Include = ["Chordstream"], Exclude = ["LN","SV"] };
    var matches = idx.Maps.Select(idx.Enrich).Where(precise.Match).ToList();
    Console.WriteLine($"practice example on local library {matches.Count}");
    var next = await new DirectCatalog().Page(f, 1, default);
    Check(next.Maps.Any(m=>b.Maps.All(first=>first.Id!=m.Id)), "live second batch distinct");
    var album = results.First();
    Console.WriteLine($"example ids {album.Id}/{album.Set}");
    var found = await new DirectCatalog().Page(new()
    {
        Query = album.Title
    }, 0, default);
    Check(found.Maps.Any(c => c.Id == album.Id), "live title search");
}
Console.WriteLine("completed " + count);

