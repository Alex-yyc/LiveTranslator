using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LiveTranslator.Updates;

internal sealed record Module(string Id,string Version,long Size,string Sha256,long Expanded,string[] Files)
{
    public string Asset => $"LiveTranslator-{Id}-{Version}.zip";
    public string Title => Id switch { "App"=>"聽譯主程式", "Engine"=>"翻譯與辨識邏輯", "Runtime"=>"Python 與 AI 套件",
        "Backend"=>"GPU 推論後端","Framework"=>".NET 執行環境","Updater"=>"更新程式",_=>Id };
}

internal sealed record Release(int Schema,string Product,string Version,string Notes,Module[] Parts)
{
    internal const string Repository="Alex-yyc/LiveTranslator";
    internal const int Limit=2*1024*1024;
    private static readonly string[] Ids=["App","Engine","Runtime","Backend","Framework","Updater"];
    internal static readonly JsonSerializerOptions Json=new() { PropertyNamingPolicy=JsonNamingPolicy.CamelCase };

    private static System.Version Parse(string s)
    {
        if(!System.Version.TryParse(s,out var v) || v.Build<0 || v.Revision>=0 || v.ToString()!=s)
            throw new InvalidDataException("更新版本編號無效。");
        return v;
    }

    internal static Release Open(string dir,string filename="version") =>
        Read(File.ReadAllBytes(Path.Combine(dir,filename+".json")),File.ReadAllBytes(Path.Combine(dir,filename+".sig")));

    internal static Release Read(byte[] data,byte[] signature)
    {
        using var rsa=RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(ReleaseKey.Public),out _);
        return Authenticate(data,signature,rsa);
    }

    internal static Release Authenticate(byte[] data,byte[] signature,RSA key)
    {
        if (data.Length>Limit || !key.VerifyData(data,signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))
            throw new InvalidDataException("更新清單簽章無效，已停止更新。");
        var manifest=JsonSerializer.Deserialize<Release>(data,Json) ?? throw new InvalidDataException();
        manifest.Validate();
        return manifest;
    }

    internal void Validate()
    {
        if(Schema!=1 || Product!="LiveTranslator-win-x64" || Notes==null || Notes.Length>8192 ||
            Parts==null || Parts.Length!=Ids.Length || !Ids.All(id=>Parts.Count(p=>p.Id==id)==1))
            throw new InvalidDataException("更新清單不適用於這個版本。");
        var version=Parse(Version);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var p in Parts)
        {
            if(Parse(p.Version)>version || p.Size is <=0 or >2147483648L || p.Expanded is <=0 or >8589934592L ||
                !Regex.IsMatch(p.Sha256,@"\A[a-f0-9]{64}\z") || p.Files is not { Length:>0 and <30000 })
                throw new InvalidDataException("元件資訊不完整。");
            foreach(var path in p.Files)
            {
                if(!names.Add(path) || !Allowed(p.Id,path))
                    throw new InvalidDataException("更新包含不允許的檔案路徑。");
            }
        }
        foreach(var file in new[]{"LiveTranslator.exe","LiveTranslator.dll","Updater.exe","Updater.dll","Engine/worker.pyc","Runtime/python.exe","Backend/llama-server.exe","hostfxr.dll"})
            if(!names.Contains(file))throw new InvalidDataException("缺少必要程式元件。");
    }

    private static bool Allowed(string id,string path)
    {
        if(string.IsNullOrWhiteSpace(path) || path.IndexOfAny(['\\',':','\0'])>=0 ||
           path.Split('/').Any(s=>s.Length==0 || s.EndsWith('.') || s.EndsWith(' ') || s.IndexOfAny(Path.GetInvalidFileNameChars())>=0))
            return false;
        return id switch {
            "App"=>path is "LiveTranslator.exe" or "LiveTranslator.dll" or "LiveTranslator.deps.json" or "LiveTranslator.runtimeconfig.json"
                          or "NOTICES.md" or "使用說明.txt" or "MIT-LICENSE.txt" or "Apache-2.0.txt",
            "Updater"=>path is "Updater.exe" or "Updater.dll" or "Updater.deps.json" or "Updater.runtimeconfig.json",
            "Engine"=>path.StartsWith("Engine/",StringComparison.Ordinal) && path.EndsWith(".pyc",StringComparison.Ordinal),
            "Runtime" or "Backend"=>path.StartsWith(id+"/",StringComparison.Ordinal),
            "Framework"=>path is "DOTNET-LICENSE.txt" or "DOTNET-ThirdPartyNotices.txt" ||
                (path.EndsWith(".dll",StringComparison.OrdinalIgnoreCase) &&
                 (!path.Contains('/') || path.StartsWith("zh-Hant/",StringComparison.Ordinal) || path.StartsWith("en/",StringComparison.Ordinal))),
            _=>false };
    }

    public Module[] ChangesFrom(Release local)
    {
        var cmp=Parse(Version).CompareTo(Parse(local.Version));
        if(cmp<0)throw new InvalidDataException("線上版本較舊，已保留本機版本。");
        var changed=new List<Module>();
        foreach(var part in Parts)
        {
            var old=local.Parts.Single(p=>p.Id==part.Id);
            if(part.Sha256==old.Sha256)
            {
                if(part.Version!=old.Version || !part.Files.SequenceEqual(old.Files) || part.Expanded!=old.Expanded || part.Size!=old.Size)
                    throw new InvalidDataException("相同元件的版本資料不一致。");
                continue;
            }
            if(cmp==0 || Parse(part.Version)<=Parse(old.Version))
                throw new InvalidDataException("更新元件版本衝突。");
            changed.Add(part);
        }
        if(cmp>0 && !changed.Any(p=>p.Id=="App"))throw new InvalidDataException("缺少新版主程式。");
        return changed.ToArray();
    }
}

internal sealed record UpdatePlan(Release Local,Release Next,byte[] Data,byte[] Signature,string? Offline=null)
{
    internal Module[] Changes=>Next.ChangesFrom(Local);
    internal long Bytes=>Changes.Sum(p=>p.Size);
}
