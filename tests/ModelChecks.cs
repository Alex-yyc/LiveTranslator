using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using LiveTranslator;

internal static class ModelChecks
{
    static void Expect(bool ok,string name)
    {
        if(!ok) throw new Exception(name);
    }

    public static async Task Import(string from,string to)
    {
        var items=ModelStore.Scan(Path.GetFullPath(from),default);
        var store=new ModelStore(to);
        Expect(store.Writable(),"Destination not writable");
        foreach(var m in ModelCatalog.All)
        {
            var pick=items.Single(i=>i.Model==m && i.Problem=="");
            if(!m.Present(store.Root)) await store.Install(m,pick.Path,null,default);
            await store.Verify(m,null,default);
            Expect(m.Complete(store.Root),"Incomplete model");
            Console.WriteLine($"PASS {m.Name} {m.Size} bytes imported and verified");
        }
    }

    public static async Task Sources()
    {
        using var http = new HttpClient{Timeout=TimeSpan.FromSeconds(45)};
        foreach(var m in ModelCatalog.All)
        foreach(var f in m.Files)
        {
            using var req=new HttpRequestMessage(HttpMethod.Get,m.Url(f));
            bool large=f.Size>5_000_000;
            if(large)req.Headers.Range=new RangeHeaderValue(f.Size-128,null);
            using var r=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead);
            r.EnsureSuccessStatusCode();
            Expect(r.Content.Headers.ContentLength is null || r.Content.Headers.ContentLength==(large?128:f.Size),f.Name);
            await using var body=await r.Content.ReadAsStreamAsync();
            if(large)
            {
                Expect(r.Content.Headers.ContentRange?.From==f.Size-128 && r.Content.Headers.ContentRange.Length==f.Size,"Range "+f.Name);
                await body.ReadExactlyAsync(new byte[128]);
            }
            else Expect(Convert.ToHexString(await SHA256.HashDataAsync(body)).Equals(f.Sha256,StringComparison.OrdinalIgnoreCase),f.Name);
            Console.WriteLine($"PASS {m.Name} {f.Name} {(large?"Range":"SHA-256")}");
        }
    }

    private sealed class Fake(byte[] bytes):HttpMessageHandler
    {
        public bool Ignore, WrongRange, Corrupt, Short;
        public long? Offset;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Offset=request.Headers.Range?.Ranges.Single().From;
            int at=Ignore ? 0 : (int)(Offset ?? 0);
            byte[] data=bytes[at..];
            if(Corrupt)data[0]^=1;
            var response=new HttpResponseMessage(at>0?HttpStatusCode.PartialContent:HttpStatusCode.OK)
            {Content=new ByteArrayContent(Short?data[..^1]:data)};
            if(at>0) response.Content.Headers.ContentRange=new ContentRangeHeaderValue(
                WrongRange?at-1:at,bytes.Length-1,bytes.Length);
            return Task.FromResult(response);
        }
    }

    private sealed class StopAfterBlock(CancellationTokenSource stop):IProgress<Transfer>
    {
        public void Report(Transfer t) { if(t.Stage=="下載中" && t.Done>0)stop.Cancel(); }
    }

    public static async Task Run()
    {
        Expect(ModelCatalog.Required(0,0).SequenceEqual([ModelCatalog.English,ModelCatalog.Standard]),"default");
        Expect(ModelCatalog.Required(1,1).SequenceEqual(ModelCatalog.Required(2,2)),"shared");
        byte[] bytes=new byte[934567];
        Random.Shared.NextBytes(bytes);
        ModelFile f=new("test.gguf",bytes.Length,Convert.ToHexString(SHA256.HashData(bytes)));
        ModelSpec spec=new("test","test","test","test","test","",f);
        string root=Directory.CreateDirectory(Path.GetFullPath(".tools/check-"+Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var fake=new Fake(bytes);
            using var http=new HttpClient(fake);
            var store=new ModelStore(root,http);
            string path=spec.Location(root);
            string source=Path.Combine(root,"copy.gguf");
            File.WriteAllBytes(source,bytes);
            Expect(ModelStore.Scan(source,default).Single().Model==null,"unknown model");
            await store.Install(spec,source,null,default);
            Expect(File.Exists(source) && spec.Complete(root),"copy source");
            try {await store.Install(spec,source,null,default);throw new Exception("overwrite");}catch(IOException){}
            store.Remove(spec);
            Expect(File.Exists(source),"unrelated file removed");
            async Task<long> Pause()
            {
                using var stop=new CancellationTokenSource();
                try {await store.Install(spec,null,new StopAfterBlock(stop),stop.Token);throw new Exception("cancel");}
                catch(OperationCanceledException){}
                long at=store.Partial(spec);
                Expect(at>0 && at<spec.Size && !File.Exists(path),"partial visible");
                return at;
            }
            async Task Fail()
            {
                try {await store.Install(spec,null,null,default);throw new Exception("bad download");}
                catch(InvalidDataException){}
                Expect(!File.Exists(path) && store.Partial(spec)==0,"invalid activated");
            }
            long resume=await Pause();
            await new ModelStore(root,http).Install(spec,null,null,default);
            Expect(fake.Offset==resume && spec.Complete(root),"restart resume");
            store.Remove(spec);
            await Pause();fake.Ignore=true;
            await store.Install(spec,null,null,default);
            await store.Verify(spec,null,default);
            store.Remove(spec);fake.Ignore=false;
            await Pause();fake.WrongRange=true;await Fail();fake.WrongRange=false;
            fake.Corrupt=true;await Fail();fake.Corrupt=false;
            fake.Short=true;await Fail();fake.Short=false;
            await Pause();store.Discard(spec);
            Expect(store.Partial(spec)==0,"cancel");
            File.WriteAllBytes(source,new byte[bytes.Length]);
            try {await store.Install(spec,source,null,default);throw new Exception("bad local copy");}
            catch(InvalidDataException){}
            Expect(!File.Exists(path) && File.Exists(source),"bad import exposed");
            Console.WriteLine("PASS catalog / import / conflicts / pause + restart / Range / HTTP 200 / corruption / short downloads / cancel");
        }
        finally { Directory.Delete(root,true); }
    }
}
