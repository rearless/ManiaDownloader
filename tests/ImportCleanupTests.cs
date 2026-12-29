using Mania;
using Realms;
using Realms.Schema;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

static class ImportCleanupTests
{
    // Use the actual mirror queue's persisted submission with a simulated lazer installation.
    internal static async Task Run(Session sent, byte[] archive, Action<bool, string> check)
    {
        var vm = new Session(sent.Store);
        var job = vm.Jobs.Single();
        var sub = vm.Sent.Single();
        var root = Directory.CreateDirectory(vm.Config.DataFolder).FullName;
        var charts = new Dictionary<string, byte[]>();
        using (var zip = new ZipArchive(new MemoryStream(archive)))
            foreach (var entry in zip.Entries)
            {
                using var input = entry.Open();
                using var buffer = new MemoryStream();
                input.CopyTo(buffer);
                var bytes = buffer.ToArray();
                charts.Add(Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes);
            }
        string Install(string hash)
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, "files", hash[..1], hash[..2]));
            var path = Path.Combine(dir.FullName, hash);
            File.WriteAllBytes(path, charts[hash]);
            return path;
        }
        bool Waiting() => vm.Sent.Count == 1 && job.State == "已发送" && File.Exists(job.Output) && File.Exists(sub.File);
        check(sub.Original != null && sub.Original == job.Download && sub.Hashes.Length == 2 && Waiting(),
            "new mirror archive and import identity survive restart before confirmation");
        Install(sub.Hashes[0]);
        await vm.Confirm();
        check(Waiting(), "partial import keeps the download and the staging copy");
        var last = Install(sub.Hashes[1]);
        await vm.Confirm();
        check(Waiting(), "files alone do not prove that lazer committed the import");

        var config = new RealmConfiguration(Path.Combine(root, "client.realm"))
        {
            IsDynamic = true,
            Schema = new RealmSchema.Builder
            {
                new ObjectSchema.Builder("BeatmapSet")
                {
                    Property.Primitive("DeletePending", RealmValueType.Bool),
                    Property.ObjectList("Beatmaps", "Beatmap")
                },
                new ObjectSchema.Builder("Beatmap") { Property.Primitive("Hash", RealmValueType.String) }
            }
        };
        void Register(bool deleted, params string[] hashes)
        {
            using var realm = Realm.GetInstance(config);
            realm.Write(() =>
            {
                var set = realm.DynamicApi.CreateObject("BeatmapSet");
                set.DynamicApi.Set("DeletePending", deleted);
                foreach (var hash in hashes)
                {
                    var map = realm.DynamicApi.CreateObject("Beatmap");
                    map.DynamicApi.Set("Hash", hash);
                    set.DynamicApi.GetList<IRealmObjectBase>("Beatmaps").Add(map);
                }
            });
        }
        Register(true, sub.Hashes);
        Register(false, sub.Hashes[0]);
        Register(false, sub.Hashes[1]);
        await vm.Confirm();
        check(Waiting(), "pending deletion and difficulties scattered over separate sets cannot trigger cleanup");
        Register(false, sub.Hashes);
        File.Delete(last);
        await vm.Confirm();
        check(Waiting(), "a registered difficulty missing from files blocks cleanup");
        File.WriteAllText(last, "incomplete write");
        await vm.Confirm();
        check(Waiting() && job.Message.Contains("内容不一致"), "a hash-shaped filename with different bytes cannot trigger deletion");
        Install(sub.Hashes[1]);
        using (File.OpenRead(job.Output))
        {
            await vm.Confirm();
            check(File.Exists(job.Output) && vm.Sent.Count == 1 && job.Message.Contains("占用"),
                "a locked original remains available for retry");
        }
        await vm.Confirm();
        var restored = new Session(sent.Store);
        check(!File.Exists(job.Output) && !File.Exists(sub.File) && File.Exists(last) && vm.Index.InLazer(job.Map) &&
            restored.Sent.Count == 0 && restored.Jobs.Single().State == "已确认" && restored.Jobs.Single().Download == null,
            "complete committed set removes only the matching original and staging file and persists confirmation");

        async Task<(Session session, Job item, Submission submission)> Import(string name, bool delete = true,
            bool cleanup = true, bool owned = true, bool manual = false, bool mixed = false)
        {
            var store = new Store(Path.Combine(sent.Store.Root, name));
            var settings = vm.Config with { Destination = store.Root, DeleteImportedPacks = delete, Cleanup = cleanup };
            var session = new Session(store, _ => { }) { Config = settings };
            var item = new Job { Map = job.Map, Output = Path.Combine(store.Root, "71.osz"), State = "已保存" };
            if (owned)
            {
                File.WriteAllBytes(item.Part, archive);
                if (mixed)
                {
                    using var zip = ZipFile.Open(item.Part, ZipArchiveMode.Update);
                    using var entry = zip.CreateEntry("standard.osu").Open();
                    entry.Write(System.Text.Encoding.UTF8.GetBytes(
                        System.Text.Encoding.UTF8.GetString(charts.Values.First()).Replace("Mode:3", "Mode:0")));
                }
                await Transfer.Publish(item, item.Part, default);
            }
            else File.WriteAllBytes(item.Output, archive);
            session.Jobs.Add(item);
            await session.Import([(item.Output, manual ? null : item.Id)]);
            return (session, item, session.Sent.Single());
        }
        var removed = await Import("removed");
        removed.session.DeleteHistory([removed.item]);
        var pending = new Session(removed.session.Store) { Config = removed.session.Config };
        check(!pending.Jobs.Single().InHistory && pending.Sent.Count == 1 &&
            File.Exists(removed.item.Output) && File.Exists(removed.submission.File),
            "removing a sent record preserves pending verification and both files across restart");
        await pending.Confirm();
        var finished = new Session(removed.session.Store);
        check(finished.Jobs.Count == 0 && finished.Sent.Count == 0 && pending.Index.InLazer(removed.item.Map) &&
            !File.Exists(removed.item.Output) && !File.Exists(removed.submission.File),
            "confirmation still applies the configured cleanup without restoring a deleted record");
        var changed = await Import("changed");
        byte[] replacement = new byte[archive.Length];
        File.WriteAllBytes(changed.item.Output, replacement);
        File.SetLastWriteTimeUtc(changed.item.Output, new DateTime(changed.item.Download!.Stamp, DateTimeKind.Utc));
        await changed.session.Confirm();
        check(File.ReadAllBytes(changed.item.Output).SequenceEqual(replacement) && changed.item.State == "已确认",
            "same-name replacement with identical length and timestamp survives cleanup");
        var keep = await Import("keep", delete: false);
        await keep.session.Confirm();
        check(File.Exists(keep.item.Output) && !File.Exists(keep.submission.File), "turning off original cleanup retains the saved download");
        using var release = new ManualResetEventSlim();
        var reimport = new Session(keep.session.Store, _ => release.Wait(TimeSpan.FromSeconds(5))) { Config = keep.session.Config };
        var previous = reimport.Jobs.Single();
        var sending = reimport.Import([(previous.Output, previous.Id)]);
        reimport.DeleteHistory([previous]);
        release.Set();
        await sending;
        check(reimport.Sent.Count == 1 && !reimport.Jobs.Single().InHistory, "finishing a re-import does not undo a concurrent deletion");
        await reimport.Confirm();
        check(new Session(keep.session.Store).Jobs.Count == 0 && File.Exists(previous.Output),
            "a removed re-import finishes verification and respects keep-original");
        var copies = await Import("keep-stage", cleanup: false);
        await copies.session.Confirm();
        check(!File.Exists(copies.item.Output) && File.Exists(copies.submission.File), "temporary copy and original have independent switches");
        var disabled = await Import("disabled");
        disabled.session.Config.DeleteImportedPacks = false;
        await disabled.session.Confirm();
        check(File.Exists(disabled.item.Output), "disabling deletion while waiting preserves the original");
        var library = await Import("protected");
        library.session.Config.Library = library.session.Config.Destination;
        await library.session.Confirm();
        check(File.Exists(library.item.Output) && library.item.State == "已确认",
            "a destination reassigned as a source library becomes protected");
        var mixed = await Import("mixed", mixed: true);
        await mixed.session.Confirm();
        check(mixed.submission.Hashes.Length == 3 && mixed.session.Sent.Count == 1 && File.Exists(mixed.item.Output),
            "a mixed-mode archive stays until non-mania difficulties are also present");
        var legacy = await Import("legacy", owned: false);
        var manual = await Import("manual", manual: true);
        await legacy.session.Confirm();
        await manual.session.Confirm();
        check(File.Exists(legacy.item.Output) && File.Exists(manual.item.Output) && legacy.submission.Original == null &&
            manual.submission.Original == null, "untracked or manually selected archives never acquire cleanup rights");
    }
}
