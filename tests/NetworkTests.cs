using Mania;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Text.Json;

static class NetworkTests
{
    // An actual TCP loopback WebDAV server. Only generated chart data is served; no song files.
    sealed class Server : IDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback,0);
        public readonly string Folder;
        public readonly Dictionary<int,byte[]> Packs = [];
        public int Count;
        public bool SawRange, HeadersOk=true;
        public string Behavior="";
        public Server()
        {
            listener.Start();
            Folder=$"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/library/";
            _=Serve();
        }
        public void Dispose()=>listener.Stop();
        async Task Serve()
        {
            while(true)
            {
                TcpClient socket;
                try { socket=await listener.AcceptTcpClientAsync(); }
                catch(Exception){return;}
                try
                {
                    using var connection=socket;
                    var stream=connection.GetStream();
                    using var reader=new StreamReader(stream,Encoding.ASCII,false,2048,true);
                    string first=(await reader.ReadLineAsync())!;
                    var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                    while(await reader.ReadLineAsync() is { Length:>0 } line)
                    {
                        int i=line.IndexOf(':');
                        headers[line[..i]]=line[(i+1)..].Trim();
                    }
                    if(headers.TryGetValue("Content-Length",out var length))
                        await reader.ReadBlockAsync(new char[int.Parse(length)]);
                    Count++;
                    HeadersOk &= headers.GetValueOrDefault("Authorization")=="Basic "+
                        Convert.ToBase64String(Encoding.UTF8.GetBytes("demo:app-test")) && !headers.ContainsKey("Cookie");
                    string status="200 OK", extra="";
                    byte[] data=[];
                    if(Behavior=="401")status="401 Denied";
                    else if(Behavior=="redirect"){status="302 Found";extra="Location: "+Folder+"other/\r\n";}
                    else if(Behavior=="404")status="404 Missing";
                    else if(first.StartsWith("PROPFIND "))
                    {
                        HeadersOk &= headers.GetValueOrDefault("Depth")=="1";
                        string xml="""<d:multistatus xmlns:d="DAV:">""";
                        foreach(var pair in Packs)
                            xml+=$"<d:response><d:href>/library/{pair.Key}%20example.osz</d:href><d:propstat><d:prop><d:getcontentlength>{pair.Value.Length}</d:getcontentlength></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>";
                        data=Encoding.UTF8.GetBytes(xml+"</d:multistatus>");status="207 Multi-Status";
                    }
                    else
                    {
                        int id=int.Parse(first.Split(' ')[1].Split('/').Last().Split('%')[0]);
                        data=Packs[id];
                        extra="ETag: \"revision\"\r\n";
                        if(headers.TryGetValue("Range",out var range))
                        {
                            SawRange=headers.GetValueOrDefault("If-Range")=="\"revision\"";
                            if(Behavior!="ignore")
                            {
                                var offset=int.Parse(range[6..^1]);
                                status="206 Partial Content";
                                extra+=$"Content-Range: bytes {(Behavior=="bad"?0:offset)}-{data.Length-1}/{data.Length}\r\n";
                                data=data[offset..];
                            }
                        }
                    }
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n{extra}Connection: close\r\nContent-Length: {data.Length}\r\n\r\n"));
                    if(Behavior=="drop" && first.StartsWith("GET /library/11%")) { Behavior=""; await stream.WriteAsync(data.AsMemory(0,150)); }
                    else await stream.WriteAsync(data);
                }
                catch(IOException) { }
            }
        }
    }
    static async Task Until(Func<bool> f)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(18));
        while(!f()) await Task.Delay(30,timeout.Token);
    }
    public static async Task Run(Store parent, Action<bool,string> check, Func<int,int,string,int,byte[]> chart)
    {
        var store=new Store(Path.Combine(parent.Root,"network"));
        var s=new Settings { Game=Path.Combine(parent.Root,"client","osu!.exe"),
            DataFolder=Path.Combine(store.Root,"lazer"),Destination=Path.Combine(store.Root,"saved"),
            Inbox=Path.Combine(store.Root,"inbox"),AutoImport=false };
        Directory.CreateDirectory(s.Inbox);
        Directory.CreateDirectory(Path.Combine(s.DataFolder,"files"));
        s.SetToken("separate-source-key");
        using var server=new Server();
        var source=RemoteLibrary.Create(server.Folder,"demo","app-test");
        check(!JsonSerializer.Serialize(source).Contains("app-test"),"WebDAV password is protected before persistence");
        foreach(var bad in new[]{"http://example.invalid/files/","https://name:pass@example.invalid/f/","file:///C:/library/","https://example.invalid/?key=value"})
        {
            try {RemoteLibrary.Create(bad,"","");throw new Exception("untrusted address allowed");}
            catch(InvalidDataException){}
        }
        check(true,"reject cleartext remote URLs, embedded credentials and query strings");
        var entries=string.Join("",new[]{"/library/1.osz","/library/2%20abc.osz","/library/3%2Fother.osz","/library/missing.osz",
            "/other/8.osz","/library/sub/9.osz","https://outside.invalid/library/10.osz","/library/11%5Cabc.osz"}
            .Select(path=>$"<response><href>{path}</href><propstat><prop/><status>HTTP/1.1 200 OK</status></propstat></response>"));
        using var listingXml=new MemoryStream(Encoding.UTF8.GetBytes("<multistatus xmlns='DAV:'>"+entries+"</multistatus>"));
        var safe=WebDav.ParseList(source.Root(),listingXml);
        check(safe.Files.Keys.SequenceEqual(new[]{1,2}),"directory listing isolates the authorized origin and direct .osz children");
        byte[] Pack(int id)
        {
            using var bytes=new MemoryStream();
            using(var zip=new ZipArchive(bytes,ZipArchiveMode.Create,true))
            {
                using var entry=zip.CreateEntry("only.osu",CompressionLevel.NoCompression).Open();
                entry.Write(chart(id*10+1,id,"Jack",7));
            }
            return bytes.ToArray();
        }
        Job Entry(int set,bool import=true)=>new(){ Map=new Chart{Set=set, Id=set*10+1, Keys=7},
            Requested=[set*10+1],ImportWhenReady=import };
        server.Packs[11]=Pack(11);server.Packs[12]=Pack(12);server.Packs[13]=Pack(13);
        var calls=new List<ProcessStartInfo>();
        var vm=new Session(store,calls.Add){Config=s};
        vm.Jobs.AddRange([Entry(11),Entry(12,false),Entry(15),Entry(16)]);
        vm.SaveJobs();
        await vm.Scan();
        var listing=await WebDav.List(source,default);
        check(listing.Files.Count==3 && server.HeadersOk,"real loopback PROPFIND with dedicated credentials, no browser cookies");
        server.Behavior="drop";
        await vm.SetRemote(source,listing);
        await Until(()=>!vm.Importing && vm.Sent.Count==1);
        var first=vm.Jobs[0];var saved=vm.Jobs[1];
        check(server.SawRange && first.Retries==1 && File.ReadAllBytes(first.Output).SequenceEqual(server.Packs[11]),
            "interrupted GET automatically retries using Range and If-Range");
        check(first.State=="已发送" && first.Download!=null && vm.Sent.Single().Original==first.Download &&
            calls.Single().ArgumentList.Count==1 && saved.State=="已保存" &&
            File.Exists(saved.Output) && !File.Exists(first.Part),"existing pending queue downloads, verifies and separates save-only from automatic import");
        check(vm.Jobs[2].State=="待获取" && vm.Index.Enrich(Entry(13).Map).Available &&
            !vm.Index.Enrich(Entry(16).Map).Available,"unmatched items retained and remote availability exposed to filters");
        check(new Session(store).Config.Remote.Enabled && server.HeadersOk,"library settings restored and tracker token isolated");
        var temp=Entry(13,false);Transfer.Resolve(temp,vm.Index,vm.Config);
        temp.Validator="\"revision\"";
        File.WriteAllBytes(temp.Part,new byte[100]);
        server.Behavior="bad";
        try {await WebDav.Download(temp,vm.Config,default);throw new Exception("wrong range accepted");}
        catch(InvalidDataException){check(!File.Exists(temp.Part) && !File.Exists(temp.Output),"malformed partial content rejected");}
        temp.Validator="\"revision\"";File.WriteAllBytes(temp.Part,new byte[90]);
        server.Behavior="ignore";
        await WebDav.Download(temp,vm.Config,default);
        check(File.ReadAllBytes(temp.Output).SequenceEqual(server.Packs[13]),"server ignoring range restarts safely");
        var mismatch=Entry(13);mismatch.Requested=[42];Transfer.Resolve(mismatch,vm.Index,vm.Config);
        File.Delete(temp.Output);
        server.Behavior="";
        try {await WebDav.Download(mismatch,vm.Config,default);throw new Exception("unexpected valid pack");}
        catch(InvalidDataException){check(!File.Exists(mismatch.Output) && !File.Exists(mismatch.Part),"wrong difficulty blocks save and import");}
        server.Behavior="404";
        try {await WebDav.Download(mismatch,vm.Config,default);throw new Exception("unexpected 404 result");}
        catch(MissingPack){check(true,"missing online file distinguished from authorization failure");}
        foreach(var failure in new[]{"401","redirect"})
        {
            server.Behavior=failure;int before=server.Count;
            try{await WebDav.List(source,default);throw new Exception("server failure ignored");}
            catch(LibraryUnavailable){check(server.Count==before+1,"library stops without redirect or repeated authorization on "+failure);}
        }
        var browser=Path.Combine(s.Inbox,"15 name.osz");
        File.WriteAllBytes(browser,Pack(15));
        File.SetLastWriteTimeUtc(browser,DateTime.UtcNow.AddMinutes(-1));
        var other=Path.Combine(s.Inbox,"other.osz");
        File.WriteAllBytes(other,Pack(19));File.SetLastWriteTimeUtc(other,DateTime.UtcNow.AddMinutes(-1));
        await vm.CheckArrivals();await Until(()=>!vm.Importing && vm.Sent.Count==2);
        check(vm.Jobs[2].State=="已发送" && File.Exists(browser) && File.Exists(other) && vm.Jobs.Count==4,
            "browser inbox stages only the matching queue item, preserves original");
        await vm.CheckArrivals();
        check(calls.Count==2 && vm.NextOfficialJob()?.Map.Set==16,"inbox does not duplicate and official sequence skips submitted jobs");
        var map=vm.Jobs[3].Map;
        check(Official.Website(map)=="https://osu.ppy.sh/beatmapsets/16#mania/161" &&
            Official.InGame(s,map).ArgumentList.Single()=="osu://b/161","official website and lazer detail arguments generated from IDs");
        var local=chart(161,16,"Jack",7);
        var hash=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(local));
        var dir=Path.Combine(s.DataFolder,"files",hash[..1],hash[..2]);
        Directory.CreateDirectory(dir);
        vm.WatchGame();
        File.WriteAllBytes(Path.Combine(dir,hash),local);
        for(int i=0;i<20 && vm.Jobs[3].State=="待获取";i++){await Task.Delay(200);await vm.CheckArrivals();}
        check(vm.Jobs[3].State=="已确认" && vm.NextOfficialJob()==null && calls.Count==2,"simulated lazer file arrival confirms group without resubmission");
        vm.StopTransfers();
    }
}
