using Mania;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

static class UpdateTests
{
    internal sealed class Handler(Func<Uri, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (request.Headers.UserAgent.ToString() != App.UserAgent || request.Headers.Authorization != null)
                throw new Exception("Unexpected update request headers");
            return Task.FromResult(reply(request.RequestUri!));
        }
    }

    sealed class CancelDownload(CancellationTokenSource stop) : IProgress<int>
    {
        public void Report(int percent)
        {
            if (percent is > 0 and < 100) stop.Cancel();
        }
    }

    const string Exe = "ManiaDownloader.exe";
    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    internal static string Release(string tag, string name = Exe, string? digest = null, bool draft = false, bool prerelease = false)
        => JsonSerializer.Serialize(new
        {
            tag_name = tag, draft, prerelease, assets = new[]
            {
                new { name, size = 73000000, state = "uploaded", digest = digest ?? "sha256:" + new string('a', 64) }
            }
        });

    public static async Task Run(Store store, Action<bool, string> check)
    {
        var zip = "ManiaDownloader-1.10-win-x64.zip";
        check(AppUpdates.Select(Release("v1.10", zip), "1.9.1") is { Version: "1.10", Name: var file } && file == zip,
            "numeric minor versions and the Windows release workflow ZIP");
        check(AppUpdates.Select(Release("1.10.1"), "1.10")?.Name == Exe &&
            AppUpdates.Select(Release("1.10"), "1.10-rc") != null, "EXE releases without v and upgrade from preview to stable");
        check(AppUpdates.Select(Release("v1.10"), "1.10.0") == null && AppUpdates.Select(Release("1.9.1"), "1.10") == null &&
            AppUpdates.Select(Release("v2.0", draft: true), "1.0") == null &&
            AppUpdates.Select(Release("v2.0", prerelease: true), "1.0") == null, "no redundant, older, draft or prerelease updates");
        foreach (var bad in new[] { Release("v2.0", "ManiaDownloader-2.0-source.zip"), Release("v2.0", digest: ""),
            Release("v2.0", digest: "sha256:bad"), Release("v2.0/../other") })
        {
            try { AppUpdates.Select(bad, "1.0"); throw new Exception("accepted unsafe release"); }
            catch (InvalidDataException) { }
        }
        check(true, "reject source archives, missing or malformed hashes and invalid tags");
        var urls = new List<Uri>();
        using var limited = new HttpClient(new Handler(url =>
        {
            urls.Add(url);
            return urls.Count switch
            {
                1 => new(HttpStatusCode.Forbidden),
                2 => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://release-assets.githubusercontent.com/asset") } },
                _ => new() { Content = new StringContent(Release("v9999.0")) }
            };
        }));
        check((await new AppUpdates(limited).Check(default))?.Version == "9999.0" && urls.Count == 3 &&
            urls[0].AbsoluteUri == "https://api.github.com/repos/rearless/ManiaDownloader/releases/latest" &&
            urls[1].AbsoluteUri == "https://github.com/rearless/ManiaDownloader/releases/latest/download/ManiaDownloader-update.json",
            "rate-limited GitHub API falls back to the repository manifest and release CDN");
        using var redirect = new HttpClient(new Handler(_ => new(HttpStatusCode.Redirect)
            { Headers = { Location = new Uri("https://github.com.evil.example/other") } }));
        try { await new AppUpdates(redirect).Check(default); throw new Exception("followed offsite redirect"); }
        catch (InvalidDataException) { check(true, "reject offsite redirects before sending a request"); }

        var root = Directory.CreateDirectory(Path.Combine(store.Root, "更新 test")).FullName;
        var exe = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, Exe));
        byte[] Package(params string[] entries)
        {
            using var data = new MemoryStream();
            using (var package = new ZipArchive(data, ZipArchiveMode.Create, true))
                foreach (var name in entries)
                {
                    using var entry = package.CreateEntry(name).Open();
                    entry.Write(exe);
                }
            return data.ToArray();
        }
        async Task<PendingUpdate> Download(byte[] bytes, string name, string? hash = null, string? version = null,
            CancellationTokenSource? stop = null)
        {
            using var http = new HttpClient(new Handler(url =>
            {
                if (url.AbsoluteUri != "https://github.com/rearless/ManiaDownloader/releases/download/v1.10/" + name)
                    throw new Exception("unexpected download URI");
                return new() { Content = new ByteArrayContent(bytes) };
            }));
            return await new AppUpdates(http).Download(new("v1.10", version ?? App.ProductVersion, name, bytes.Length,
                hash ?? Hash(bytes)), root, stop == null ? new Progress<int>() : new CancelDownload(stop), stop?.Token ?? default);
        }
        using (await Download(exe, Exe))
            check(File.ReadAllBytes(Directory.GetFiles(root).Single()).SequenceEqual(exe), "verified standalone EXE download");
        using (await Download(Package(Exe, "../outside.bin", "docs/file"), zip))
            check(File.ReadAllBytes(Directory.GetFiles(root).Single()).SequenceEqual(exe) &&
                !File.Exists(Path.Combine(store.Root, "outside.bin")), "only the ZIP root executable is staged");
        foreach (var bad in new Func<Task<PendingUpdate>>[] {
            () => Download(exe, Exe, hash: new string('0', 64)), () => Download(exe, Exe, version: "0.0.0"),
            () => Download(Package("nested/" + Exe), zip), () => Download(Package(Exe, Exe), zip) })
        {
            try { using var unexpected = await bad(); throw new Exception("accepted bad package"); }
            catch (InvalidDataException) { }
        }
        using var stop = new CancellationTokenSource();
        try { using var unexpected = await Download(exe, Exe, stop: stop); throw new Exception("not cancelled"); }
        catch (OperationCanceledException) { }
        check(!Directory.EnumerateFiles(root).Any(), "failed hash, version, invalid ZIPs and cancellation leave no staged files");
        var original = Path.Combine(root, Exe);
        File.WriteAllText(original, "original");
        using (var pending = await Download(exe, Exe))
        {
            File.AppendAllText(Directory.GetFiles(root, "*.part").Single(), "changed");
            try { pending.Install(original); throw new Exception("installed modified program"); }
            catch (IOException e) when (e.InnerException is InvalidDataException) { }
        }
        check(File.ReadAllText(original) == "original" && Directory.GetFiles(root).Length == 1,
            "installation rechecks bytes and restores the original on tampering");
        var invalid = Path.Combine(root, "invalid.part");
        File.WriteAllText(invalid, "invalid application");
        using (var pending = new PendingUpdate(invalid, Hash(File.ReadAllBytes(invalid))))
        {
            try { pending.Install(original); throw new Exception("invalid image launched"); }
            catch (IOException e) when (e.InnerException is System.ComponentModel.Win32Exception) { }
        }
        check(File.ReadAllText(original) == "original" && Directory.GetFiles(root).Length == 1,
            "a failed Windows launch restores the original executable");
    }

    // Run two copies of just the test apphost next to its DLLs. The actual app,
    // installed versions and user profile are never started or replaced.
    public static async Task Handoff(Action<bool, string> check)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, $"ManiaUpdateTest-{Guid.NewGuid():N}.exe");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Tests.exe"), exe);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "--update-probe" }
            })!;
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(40));
            check(process.ExitCode == 0, "running test executable accepts replacement startup signal");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!File.Exists(exe + ".ok")) await Task.Delay(50, timeout.Token);
            check(File.Exists(exe), "replacement waits for previous process exit and cleans up its backup");
        }
        finally
        {
            File.Delete(exe + ".ok");
            // The replacement may still be exiting immediately after it wrote the marker.
            for (int i = 0; ; i++)
            {
                try { File.Delete(exe); break; }
                catch (UnauthorizedAccessException) when (i < 50) { await Task.Delay(50); }
            }
        }
    }

    public static void Probe(string[] args)
    {
        var exe = Environment.ProcessPath!;
        if (!Path.GetFileName(exe).StartsWith("ManiaUpdateTest-")) throw new Exception("not an isolated test host");
        if (args is ["--update-probe"])
        {
            File.Copy(exe, exe + ".part");
            using var pending = new PendingUpdate(exe + ".part", Hash(File.ReadAllBytes(exe)));
            pending.Install(exe);
        }
        else if (PendingUpdate.Handoff(args, out var backup) && File.Exists(backup))
        {
            File.Delete(backup);
            File.WriteAllText(exe + ".ok", "");
        }
    }
}
