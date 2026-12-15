using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using LiveTranslator;
using LiveTranslator.Updates;

// Test keys only. This project never signs releases or uses the Windows release key.
namespace LiveTranslator.Updates;

internal static class ReleaseKey
{
    internal static readonly RSA Key=RSA.Create(2048);
    internal static string Public=>Convert.ToBase64String(Key.ExportSubjectPublicKeyInfo());
}

internal static class Program
{
    private static void Expect(bool check,string name)
    {
        if(!check)throw new Exception(name);
    }

    private static byte[] Sign(byte[] data)=>ReleaseKey.Key.SignData(data,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
    private static void Record(ZipArchive zip,string name,byte[] bytes)
    {
        using var stream=zip.CreateEntry(name).Open();
        stream.Write(bytes);
    }
    private static void Fail(Action call)
    {
        try {call();}
        catch(InvalidDataException) {return;}
        throw new Exception("Expected rejection");
    }

    static async Task Main()
    {
        string home=Directory.CreateDirectory(Path.GetFullPath(".tools/update-test-"+Guid.NewGuid().ToString("N"))).FullName;
        string PathIn(string file)=>Path.Combine(home,file);
        string Hash(byte[] b)=>Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
        Module Make(string id,params string[] files)=>new(id,"1.3.0",7,Hash([1]),7,files);
        var initial=new Release(1,"LiveTranslator-win-x64","1.3.0","Test",[
            Make("App","LiveTranslator.exe","LiveTranslator.dll","NOTICES.md"),Make("Updater","Updater.exe","Updater.dll"),
            Make("Framework","hostfxr.dll"),Make("Runtime","Runtime/python.exe"),Make("Backend","Backend/llama-server.exe"),
            Make("Engine","Engine/worker.pyc")]);
        try
        {
            foreach(string name in initial.Parts.SelectMany(p=>p.Files).Concat(["Models/keep","Settings/keep"]))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PathIn(name))!);
                File.WriteAllText(PathIn(name),"original");
            }
            var baseline=JsonSerializer.SerializeToUtf8Bytes(initial,Release.Json);
            File.WriteAllBytes(PathIn("version.json"),baseline);
            File.WriteAllBytes(PathIn("version.sig"),Sign(baseline));
            byte[] newApp;
            using(var memory=new MemoryStream())
            {
                using(var z=new ZipArchive(memory,ZipArchiveMode.Create,true))
                {
                    Record(z,"LiveTranslator.exe","new"u8.ToArray());
                    Record(z,"LiveTranslator.dll","new"u8.ToArray());
                    Record(z,"使用說明.txt","new"u8.ToArray());
                }
                newApp=memory.ToArray();
            }
            var update=new Module("App","1.3.1",newApp.Length,Hash(newApp),9,["LiveTranslator.exe","LiveTranslator.dll","使用說明.txt"]);
            var next=initial with {Version="1.3.1",Parts=[update,..initial.Parts.Skip(1)]};
            var manifest=JsonSerializer.SerializeToUtf8Bytes(next,Release.Json);
            byte[] sig=Sign(manifest);
            Expect(Release.Read(manifest,sig).ChangesFrom(initial).Single().Id=="App","Changed module");
            Fail(()=>Release.Read([..manifest,32],sig));
            Fail(()=>initial.ChangesFrom(next));
            foreach(string unsafeName in new[]{"../x","Models/keep","Settings/keep","Backend/../Models/data","Engine/..\\x.pyc"})
                Fail(()=>(next with {Parts=[update with {Files=[unsafeName]},..initial.Parts.Skip(1)]}).Validate());
            string bundle=PathIn("offline.zip");
            void Pack(byte[] app)
            {
                using var file=File.Create(bundle);
                using var zip=new ZipArchive(file,ZipArchiveMode.Create);
                Record(zip,"manifest.json",manifest);
                Record(zip,"manifest.sig",sig);
                Record(zip,update.Asset,app);
            }
            var client=new UpdateClient();
            byte[] corrupt=newApp.ToArray();corrupt[0]^=1;
            Pack(corrupt);
            var plan=await client.Check(home,default,bundle);
            try {await client.Stage(home,plan,null,default);throw new Exception("Accepted corrupt data");}
            catch(InvalidDataException){}
            Pack(newApp);
            void Unchanged()
            {
                foreach(string name in new[]{"Models/keep","Settings/keep","Engine/worker.pyc","Runtime/python.exe","Backend/llama-server.exe"})
                    Expect(File.ReadAllText(PathIn(name))=="original","Preserve "+name);
            }
            var job=await client.Stage(home,plan,null,default);
            try {Install.Apply(home,job,()=>false);throw new Exception("Failed launch accepted");}
            catch(IOException){}
            Expect(Release.Open(home).Version=="1.3.0" && File.Exists(PathIn("NOTICES.md")) &&
                File.ReadAllText(PathIn("LiveTranslator.exe"))=="original" && !File.Exists(PathIn("使用說明.txt")),"Rollback");
            Unchanged();
            job=await client.Stage(home,plan,null,default);
            using(var locked=File.Open(PathIn("LiveTranslator.dll"),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                try {Install.Apply(home,job,()=>true);throw new Exception("Locked file accepted");}
                catch(IOException){}
                catch(UnauthorizedAccessException){}
            }
            Expect(Release.Open(home).Version=="1.3.0" && File.ReadAllText(PathIn("LiveTranslator.exe"))=="original","Locked rollback");
            job=await client.Stage(home,plan,null,default);
            Install.Apply(home,job,()=>Release.Open(home).Version=="1.3.1");
            Expect(File.ReadAllText(PathIn("LiveTranslator.exe"))=="new" && !File.Exists(PathIn("NOTICES.md")) &&
                File.ReadAllText(Path.Combine(job,"previous","LiveTranslator.exe"))=="original","Install and backup");
            Expect((await client.Check(home,default,bundle)).Changes.Length==0,"No duplicate update");
            Unchanged();
            Console.WriteLine("PASS signed offline upgrade / old and corrupt packages / launch and file lock rollback / backups / preferences and models preserved");
        }
        finally {Directory.Delete(home,true);}
    }
}
