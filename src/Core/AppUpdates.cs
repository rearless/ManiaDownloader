using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Mania;

internal sealed record AppUpdate(string Tag, string Version, string Name, long Size, string Sha256);

internal sealed class AppUpdates(HttpClient http)
{
    const string Repo = "rearless/ManiaDownloader";
    const string Releases = $"https://github.com/{Repo}/releases";
    const string Exe = "ManiaDownloader.exe";
    const long Limit = 300L * 1024 * 1024;
    internal static readonly AppUpdates Shared = new(new HttpClient(new SocketsHttpHandler
    {
        UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }));

    // The small fallback manifest uploaded by release.yml uses the same fields as GitHub.
    sealed record Release(string tag_name, bool draft, bool prerelease, Asset[] assets);
    sealed record Asset(string name, string state, long size, string? digest);

    internal static AppUpdate? Select(string json, string current)
    {
        var release = JsonSerializer.Deserialize<Release>(json) ?? throw new InvalidDataException("版本信息为空。");
        if (release.draft || release.prerelease) return null;
        var tag = release.tag_name;
        if (tag == null || !Regex.IsMatch(tag, @"\Av?[0-9]+\.[0-9]+(?:\.[0-9]+)?\z"))
            throw new InvalidDataException("发布标签不是正式版本号。");
        var version = tag.TrimStart('v');
        static Version Number(string value)
        {
            if (!Version.TryParse(value, out var v)) throw new InvalidDataException("无法识别版本号。");
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
        var parts = current.Split('-', 2);
        int comparison = Number(version).CompareTo(Number(parts[0]));
        if (comparison < 0 || comparison == 0 && parts.Length == 1) return null;

        foreach (var name in new[] { Exe, $"ManiaDownloader-{version}-win-x64.zip" })
        {
            var asset = release.assets?.FirstOrDefault(a => a.name == name && a.state == "uploaded");
            if (asset == null) continue;
            if (asset.size is <= 0 or > Limit || asset.digest == null ||
                !Regex.IsMatch(asset.digest, @"\Asha256:[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("更新文件缺少有效的大小或 SHA-256 校验值。");
            return new(tag, version, name, asset.size, asset.digest[7..]);
        }
        throw new InvalidDataException("新版本尚未提供 Windows x64 运行包。");
    }

    async Task<HttpResponseMessage> Get(Uri url, CancellationToken ct)
    {
        for (int hop = 0; hop < 5; hop++)
        {
            if (url.Scheme != "https" || url.Port != 443 || url.UserInfo != "" ||
                url.IdnHost is not ("api.github.com" or "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new InvalidDataException("更新地址不属于 GitHub 发布服务。");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd(App.UserAgent);
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return response;
            using (response)
            {
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is Uri next)
                    url = new Uri(url, next);
                else response.EnsureSuccessStatusCode();
            }
        }
        throw new InvalidDataException("更新地址跳转次数过多。");
    }

    async Task<string> Metadata(string url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await Get(new Uri(url), timeout.Token).ConfigureAwait(false);
        await response.Content.LoadIntoBufferAsync(1024 * 1024, timeout.Token).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
    }

    internal async Task<AppUpdate?> Check(CancellationToken ct)
    {
        string json;
        try { json = await Metadata($"https://api.github.com/repos/{Repo}/releases/latest", ct); }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException)
        {
            try { json = await Metadata($"{Releases}/latest/download/ManiaDownloader-update.json", ct); }
            catch (HttpRequestException) when (e is HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests })
            {
                throw new IOException("GitHub 暂时限制了更新检查，请稍后再试。");
            }
        }
        return Select(json, App.ProductVersion);
    }

    // Keep the archive private and extract only the root executable into a unique sibling of the running app.
    internal async Task<PendingUpdate> Download(AppUpdate update, string directory, IProgress<int> progress, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        ct = timeout.Token;
        var path = Path.Combine(directory, $".mania-{Guid.NewGuid():N}.part");
        using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Delete, 81920, true);
        // Closing the app can stop async continuations. Mark the partial file for
        // deletion synchronously on cancellation, even if a write is in flight.
        using var cleanup = ct.Register(() => PendingUpdate.Remove(path));
        try
        {
            bool zip = update.Name != Exe;
            using var archive = zip ? new FileStream(path + ".download", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose) : null;
            var url = new Uri($"{Releases}/download/{update.Tag}/{update.Name}");
            using var response = await Get(url, ct).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength is long length && length != update.Size)
                throw new InvalidDataException("下载大小与发布信息不符。");
            using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var hash = await Copy(input, archive ?? target, update.Size, progress, ct).ConfigureAwait(false);
            if (!hash.Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新文件 SHA-256 校验失败，已取消安装。");
            if (archive != null)
            {
                archive.Position = 0;
                using var package = new ZipArchive(archive, ZipArchiveMode.Read, true);
                var matches = package.Entries.Where(e => e.FullName.Equals(Exe, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length != 1 || matches[0].Length is <= 0 or > Limit)
                    throw new InvalidDataException("运行包中没有唯一有效的 ManiaDownloader.exe。");
                using var exe = matches[0].Open();
                hash = await Copy(exe, target, matches[0].Length, null, ct).ConfigureAwait(false);
            }
            target.Dispose();
            var info = FileVersionInfo.GetVersionInfo(path);
            if (info.ProductName != "ManiaDownloader" || info.ProductVersion?.Split('+')[0] != update.Version)
                throw new InvalidDataException("程序名称或版本与发布信息不符。");
            ct.ThrowIfCancellationRequested();
            return new PendingUpdate(path, hash);
        }
        catch
        {
            target.Dispose();
            PendingUpdate.Remove(path);
            throw;
        }
    }

    static async Task<string> Copy(Stream source, Stream destination, long expected, IProgress<int>? progress, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        long total = 0;
        int last = -1;
        int n;
        while ((n = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            total += n;
            if (total > expected) throw new InvalidDataException("更新文件超出预计大小。");
            hash.AppendData(buffer, 0, n);
            await destination.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            int percent = (int)(100 * total / expected);
            if (percent != last) progress?.Report(last = percent);
        }
        if (total != expected) throw new InvalidDataException("更新文件下载不完整。");
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
