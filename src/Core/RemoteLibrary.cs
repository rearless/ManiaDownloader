using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace Mania;

public sealed record RemoteLibrary(string Folder = "", string User = "", string Credential = "")
{
    [JsonIgnore] public bool Enabled => !string.IsNullOrWhiteSpace(Folder);
    public Uri Root()
    {
        if (!Uri.TryCreate(Folder, UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" && !(uri.Scheme=="http" && uri.IsLoopback) ||
            uri.UserInfo!="" || uri.Query!="" || uri.Fragment!="" || string.IsNullOrEmpty(uri.Host))
            throw new InvalidDataException("请填写 HTTPS 文件夹地址，不要在地址里填密码、参数或分享口令");
        if (User.IndexOfAny([':', '\n', '\r']) >= 0)
            throw new InvalidDataException("WebDAV 用户名格式无效");
        return new Uri(uri.AbsoluteUri.TrimEnd('/')+"/");
    }
    byte[] Context() => Encoding.UTF8.GetBytes(Root().AbsoluteUri + "\n" + User);
    public static RemoteLibrary Create(string folder, string user,string password)
    {
        var config = new RemoteLibrary(folder.Trim(),user.Trim());
        config = config with { Folder=config.Root().AbsoluteUri };
        if(password.Length == 0) return config;
        if(config.User.Length == 0) throw new InvalidDataException("请输入文件库用户名");
        return config with { Credential = Convert.ToBase64String(ProtectedData.Protect(
            Encoding.UTF8.GetBytes(password),config.Context(),DataProtectionScope.CurrentUser)) };
    }
    internal AuthenticationHeaderValue? Authorization()
    {
        if(User=="")return null;
        var password = Credential=="" ? "" : Encoding.UTF8.GetString(ProtectedData.Unprotect(
            Convert.FromBase64String(Credential),Context(),DataProtectionScope.CurrentUser));
        return new("Basic",Convert.ToBase64String(Encoding.UTF8.GetBytes(User+":"+password)));
    }
}
public sealed record RemotePack(int Set, string Name, long Size);
public sealed record RemoteCatalog(string Folder, Dictionary<int, RemotePack> Files);
public class LibraryUnavailable(string message) : IOException(message);
public class MissingPack() : IOException("联网文件库已无此文件，可重新匹配");

public static class WebDav
{
    const long MaxSize = 2L * 1024 * 1024 * 1024;
    static readonly HttpClient client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, ConnectTimeout=TimeSpan.FromSeconds(12),
        AutomaticDecompression=DecompressionMethods.None, PooledConnectionLifetime=TimeSpan.FromMinutes(4)
    }) { Timeout=TimeSpan.FromSeconds(35) };
    static readonly SemaphoreSlim gate = new(1,1);
    static DateTimeOffset next;
    static async Task<HttpResponseMessage> Send(RemoteLibrary config,HttpRequestMessage request,CancellationToken ct)
    {
        if(request.RequestUri==null || !config.Root().IsBaseOf(request.RequestUri))
            throw new InvalidDataException("文件不在已授权目录内");
        request.Headers.UserAgent.ParseAdd("ManiaDownloader/1.9");
        request.Headers.Authorization = config.Authorization();
        await gate.WaitAsync(ct);
        try
        {
            var pause = next-DateTimeOffset.UtcNow;
            if(pause>TimeSpan.Zero) await Task.Delay(pause,ct);
            next=DateTimeOffset.UtcNow.AddMilliseconds(800);
            HttpResponseMessage response;
            try { response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct); }
            catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new IOException("连接联网文件库超时");}
            catch(HttpRequestException e) { throw new IOException("无法连接文件库，请检查网络、证书和地址",e); }
            int status=(int)response.StatusCode;
            if(response.IsSuccessStatusCode || status==416) return response;
            using(response)
            {
                if(status is 401 or 403) throw new LibraryUnavailable("文件库拒绝访问，请检查账号、应用密码和目录读取权限");
                if(status is 404 or 410 && request.Method==HttpMethod.Get) throw new MissingPack();
                if(status is >=300 and <400) throw new LibraryUnavailable("文件库发生重定向，未转发凭据。请填写最终 WebDAV 文件夹地址");
                if(status is 429 or 503)
                {
                    var retry = response.Headers.RetryAfter;
                    var delay=retry?.Delta ?? (retry?.Date-DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(8);
                    if(delay.TotalSeconds>30) throw new LibraryUnavailable($"服务繁忙，请在 {Math.Ceiling(delay.TotalSeconds)} 秒后继续");
                    if(delay.TotalSeconds>=1)next=DateTimeOffset.UtcNow+delay;
                    throw new IOException("服务繁忙，正在限速");
                }
                if (status==405) throw new LibraryUnavailable("该目录不支持 WebDAV 列表，请检查文件库地址");
                if (status>=400 && status<500) throw new LibraryUnavailable($"无法读取文件库，HTTP {status}");
                throw new IOException($"联网文件库返回 HTTP {status}");
            }
        }
        finally { gate.Release(); }
    }
    public static int SetFromName(string name)
    {
        if (!name.EndsWith(".osz",StringComparison.OrdinalIgnoreCase) || name.Length>512 ||
            name.Any(c=>char.IsControl(c)||"/\\:?#%".Contains(c)))return 0;
        var stem=name.AsSpan(0,name.Length-4);
        int n=0;
        while(n<stem.Length && char.IsAsciiDigit(stem[n])) n++;
        if(n==0 || n<stem.Length && !" -_.".Contains(stem[n]))return 0;
        return int.TryParse(stem[..n],out int id) && id>0 ? id : 0;
    }
    public static RemoteCatalog ParseList(Uri folder, Stream stream)
    {
        using var reader=XmlReader.Create(stream,new XmlReaderSettings{
            DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null, MaxCharactersInDocument=24_000_000 });
        var doc=XDocument.Load(reader);
        XNamespace d="DAV:";
        if (doc.Root?.Name!=d+"multistatus") throw new InvalidDataException("该地址未返回 WebDAV 文件列表");
        Dictionary<int, RemotePack> list = [];
        foreach (var entry in doc.Root.Elements(d+"response"))
        {
            var href=entry.Element(d+"href")?.Value;
            if(string.IsNullOrWhiteSpace(href) || !Uri.TryCreate(folder,href,out var uri) ||
                uri.UserInfo!="" || uri.Query!="" || uri.Fragment!="" || !folder.IsBaseOf(uri) ||
                uri.AbsolutePath.EndsWith('/') || uri.Segments.Length!=folder.Segments.Length+1) continue;
            var name=Uri.UnescapeDataString(uri.Segments[^1]);
            int id=SetFromName(name);
            if(id<=0) continue;
            var props=entry.Elements(d+"propstat").Where(p=>p.Element(d+"status")?.Value.Contains(" 200")==true)
                .Elements(d+"prop").ToList();
            if (props.Count==0 || props.Descendants(d+"collection").Any())continue;
            long size=long.TryParse(props.Elements(d+"getcontentlength").FirstOrDefault()?.Value,out long n)?n:-1;
            if(size is 0 or >MaxSize)continue;
            if (!list.ContainsKey(id) || name.Equals($"{id}.osz",StringComparison.OrdinalIgnoreCase))list[id]=new(id,name,size);
        }
        return new(folder.AbsoluteUri,list);
    }
    public static async Task<RemoteCatalog> List(RemoteLibrary config,CancellationToken ct)
    {
        var folder=config.Root();
        using var req=new HttpRequestMessage(new HttpMethod("PROPFIND"),folder);
        req.Headers.Add("Depth","1");
        req.Content=new StringContent("""<?xml version="1.0" encoding="utf-8"?><d:propfind xmlns:d="DAV:"><d:prop><d:resourcetype/><d:getcontentlength/></d:prop></d:propfind>""",Encoding.UTF8,"application/xml");
        using var response=await Send(config,req,ct);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        await response.Content.LoadIntoBufferAsync(24_000_000,timeout.Token);
        using var input=await response.Content.ReadAsStreamAsync(timeout.Token);
        return ParseList(folder,input);
    }
    public static async Task Download(Job j,Settings s,CancellationToken ct)
    {
        var pack=j.Network ?? throw new InvalidDataException("没有可用的联网文件");
        var root=s.Remote.Root();
        if (pack.Set!=j.Map.Set || pack.Set<=0 || SetFromName(pack.Name)!=pack.Set || root.AbsoluteUri!=j.NetworkRoot)
            throw new InvalidDataException("文件库或谱面组已变化，请重新匹配");
        Transfer.Validate(s);
        if (!string.Equals(j.Output,Path.Combine(s.Destination,pack.Set+".osz"),StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(j.Id,"N",out _)) throw new InvalidDataException("保存位置已变化，请重新匹配");
        if(File.Exists(j.Output)) throw new InvalidDataException("同名文件存在，未覆盖，请重新匹配");
        Directory.CreateDirectory(s.Destination);
        if(File.Exists(j.Part) && File.GetAttributes(j.Part).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("临时文件路径无效");
        var target=new Uri(root,Uri.EscapeDataString(pack.Name));
        var existing=File.Exists(j.Part)?new FileInfo(j.Part).Length:0;
        bool resume=existing>0 && existing<MaxSize && (pack.Size<0 || existing<pack.Size) &&
            EntityTagHeaderValue.TryParse(j.Validator,out var stored) && !stored.IsWeak && stored.Tag!="*";
        try
        {
            for (int attempt=0;attempt<2;attempt++)
            {
                using var req=new HttpRequestMessage(HttpMethod.Get,target);
                if(resume)
                {
                    req.Headers.Range=new RangeHeaderValue(existing,null);
                    req.Headers.IfRange=new RangeConditionHeaderValue(EntityTagHeaderValue.Parse(j.Validator));
                }
                using var response=await Send(s.Remote,req,ct);
                if(response.StatusCode==HttpStatusCode.RequestedRangeNotSatisfiable && resume) {resume=false;continue;}
                var status=response.StatusCode;
                var h=response.Content.Headers;
                long start=0;
                var tag=response.Headers.ETag;
                var validator=tag is {IsWeak:false} ? tag.ToString() : "";
                long expected=h.ContentLength??-1;
                if(status==HttpStatusCode.PartialContent)
                {
                    var range=h.ContentRange;
                    if(!resume || range==null || range.Unit!="bytes" || range.From!=existing ||
                        range.Length==null || range.To!=range.Length-1 || expected>=0 && expected!=range.Length-existing ||
                        validator!="" && validator!=j.Validator) throw new InvalidDataException("服务器返回了错误的续传区间或版本");
                    start=existing; expected=range.Length.Value;
                    if(validator=="")validator=j.Validator;
                }
                else if(status!=HttpStatusCode.OK) throw new InvalidDataException("服务器未返回完整谱包");
                if (h.ContentEncoding.Count>0 || h.ContentType?.MediaType is "text/html" or "application/json" ||
                    expected is >MaxSize or 0 || pack.Size>0 && expected>0 && pack.Size!=expected)
                    throw new InvalidDataException("文件类型、大小或版本不符，请检查文件库并重新匹配");
                j.Total=expected>0?expected:Math.Max(0,pack.Size);
                j.Done=start;
                j.Message=start>0?"联网续传":"联网下载";
                using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);
                idle.CancelAfter(TimeSpan.FromSeconds(35));
                await using var input=await response.Content.ReadAsStreamAsync(idle.Token);
                await using(var file=new FileStream(j.Part,FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,131072,true))
                {
                    if(start>0 && file.Length!=start)throw new InvalidDataException("续传文件大小已变化");
                    file.SetLength(start); file.Position=start; j.Validator=validator;
                    var buf=new byte[131072];
                    while(true)
                    {
                        idle.CancelAfter(TimeSpan.FromSeconds(35));
                        int read=await input.ReadAsync(buf,idle.Token);
                        if(read==0)break;
                        if(j.Done+read>MaxSize || j.Total>0 && j.Done+read>j.Total)throw new InvalidDataException("文件超过允许的大小");
                        await file.WriteAsync(buf.AsMemory(0,read),ct);
                        j.Done+=read;
                    }
                    await file.FlushAsync(ct);
                }
                if(j.Total>0 && j.Done!=j.Total)throw new IOException("下载未完成");
                j.Total=j.Done;
                j.Message="正在校验完整性及谱面 ID";
                if (start==0 && h.ContentMD5 is byte[] digest)
                {
                    await using var local=File.OpenRead(j.Part);
                    var computed=await MD5.HashDataAsync(local,ct);
                    if(!digest.SequenceEqual(computed)) throw new InvalidDataException("服务端文件校验不通过");
                }
                var maps=Archive.Read(j.Part,false,true,ct);
                Transfer.VerifyTarget(j,maps);
                ct.ThrowIfCancellationRequested();
                File.Move(j.Part,j.Output,false);
                j.Validator="";
                return;
            }
        }
        catch (InvalidDataException) { j.Validator=""; Transfer.Discard(j); throw; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("文件下载超时"); }
    }
}
