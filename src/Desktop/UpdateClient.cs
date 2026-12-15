using LiveTranslator.Updates;
using System.IO;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;

namespace LiveTranslator;

internal sealed class UpdateClient
{
    internal static string? FindCli()
    {
        var search=new[]{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"GitHub CLI")}
            .Concat((Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator));
        return search.Where(Path.IsPathFullyQualified).Select(p=>Path.Combine(p,"gh.exe")).FirstOrDefault(File.Exists);
    }

    private static async Task Copy(Stream input,Stream output,long max,Action<long>? report,CancellationToken token)
    {
        byte[] buffer=new byte[256*1024];
        long total=0;
        while(true)
        {
            int count=await input.ReadAsync(buffer,token);
            if(count==0)break;
            total+=count;
            if(total>max)throw new InvalidDataException("更新檔案超出預期大小。");
            await output.WriteAsync(buffer.AsMemory(0,count),token);
            report?.Invoke(total);
        }
        await output.FlushAsync(token);
    }

    private static async Task Fetch(string? version,string name,Stream output,long max,Action<long>? report,CancellationToken token)
    {
        string gh=FindCli()??throw new IOException("找不到 GitHub CLI。請先從私人發布頁下載更新包，選「匯入更新包」。");
        var info=new ProcessStartInfo(gh){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
            RedirectStandardError=true,RedirectStandardInput=true};
        info.ArgumentList.Add("release");info.ArgumentList.Add("download");
        if(version!=null)info.ArgumentList.Add("v"+version);
        foreach(string arg in new[]{"--repo","github.com/"+Release.Repository,"--pattern",name,"--output","-"})
            info.ArgumentList.Add(arg);
        info.Environment["GH_PROMPT_DISABLED"]="1";
        info.Environment["GH_NO_UPDATE_NOTIFIER"]="1";
        info.Environment["GH_NO_EXTENSION_UPDATE_NOTIFIER"]="1";
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        using var proc=Process.Start(info)??throw new IOException("GitHub CLI 啟動失敗。");
        proc.StandardInput.Close();
        var drain=proc.StandardError.BaseStream.CopyToAsync(Stream.Null);
        using var stop=timeout.Token.Register(()=>{try { if(!proc.HasExited)proc.Kill(true); } catch { }});
        try
        {
            await Copy(proc.StandardOutput.BaseStream,output,max,n=>{
                timeout.CancelAfter(TimeSpan.FromSeconds(90));
                report?.Invoke(n);
            },timeout.Token);
            await proc.WaitForExitAsync(timeout.Token);
            await drain;
            timeout.Token.ThrowIfCancellationRequested();
            if(proc.ExitCode!=0)throw new IOException("無法下載私人 Release。請確認 GitHub CLI 已登入且有權限，或改用匯入更新包。");
        }
        finally { if(!proc.HasExited)timeout.Cancel(); }
    }

    private static ZipArchiveEntry Entry(ZipArchive zip,string name,long max)
    {
        var entry=zip.GetEntry(name)??throw new InvalidDataException("更新包缺少 "+name+"。請依版本順序更新或重新解壓縮完整包。");
        if(entry.Length>max)throw new InvalidDataException("更新包大小不符。");
        return entry;
    }

    internal async Task<UpdatePlan> Check(string home,CancellationToken token,string? offline=null)
    {
        var local=Release.Open(home);
        using var data=new MemoryStream();
        using var sig=new MemoryStream();
        using var zip=offline==null?null:ZipFile.OpenRead(offline);
        if(zip!=null)
        {
            using var json=Entry(zip,"manifest.json",Release.Limit).Open();
            using var signature=Entry(zip,"manifest.sig",4096).Open();
            await Copy(json,data,Release.Limit,null,token);
            await Copy(signature,sig,4096,null,token);
        }
        else
        {
            await Fetch(null,"manifest.json",data,Release.Limit,null,token);
            await Fetch(null,"manifest.sig",sig,4096,null,token);
        }
        var next=Release.Read(data.ToArray(),sig.ToArray());
        var changes=next.ChangesFrom(local);
        if(zip!=null)foreach(var part in changes)
            if(Entry(zip,part.Asset,part.Size).Length!=part.Size)throw new InvalidDataException("元件大小不符。");
        return new(local,next,data.ToArray(),sig.ToArray(),offline);
    }

    internal async Task<string> Stage(string home,UpdatePlan plan,IProgress<(string Text,long Bytes)>? progress,CancellationToken token)
    {
        var local=Release.Open(home);
        var next=Release.Read(plan.Data,plan.Signature);
        var parts=next.ChangesFrom(local);
        if(local.Version!=plan.Local.Version || parts.Length==0)throw new InvalidDataException("版本已變更，請重新檢查。");
        long needed=parts.Sum(p=>p.Size+p.Expanded)+local.Parts.Where(p=>p.Id is "Framework" or "Updater" || parts.Any(c=>c.Id==p.Id)).Sum(p=>p.Expanded);
        if(Path.GetPathRoot(home) is {Length:3} drive && new DriveInfo(drive).AvailableFreeSpace<needed+200_000_000)
            throw new IOException("請預留 "+ModelSpec.Format(needed+200_000_000)+" 磁碟空間供下載、解壓縮及備份。");
        string job=Install.NewJob(home);
        try
        {
            File.WriteAllBytes(Path.Combine(job,"manifest.json"),plan.Data);
            File.WriteAllBytes(Path.Combine(job,"manifest.sig"),plan.Signature);
            long done=0;
            using var package=plan.Offline==null?null:ZipFile.OpenRead(plan.Offline);
            foreach(var part in parts)
            {
                string path=Install.Inside(job,part.Asset);
                await using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,262144,true))
                {
                    long last=0;
                    void Report(long n)
                    {
                        if(n==part.Size || n-last>=1024*1024)
                        {
                            progress?.Report(((package==null?"下載 ":"匯入 ")+part.Title,done+n));last=n;
                        }
                    }
                    if(package==null)await Fetch(part.Version,part.Asset,output,part.Size,Report,token);
                    else
                    {
                        using var input=Entry(package,part.Asset,part.Size).Open();
                        await Copy(input,output,part.Size,Report,token);
                    }
                }
                done+=part.Size;
                progress?.Report(("驗證 "+part.Title,done));
                await using var file=File.OpenRead(path);
                if(file.Length!=part.Size || !Convert.ToHexString(await SHA256.HashDataAsync(file,token)).Equals(part.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(part.Title+" 驗證失敗。");
            }
            token.ThrowIfCancellationRequested();
            progress?.Report(("準備重新啟動",done));
            Install.PrepareRunner(home,job,local);
            token.ThrowIfCancellationRequested();
            return job;
        }
        catch {Install.ClearDownloads(job,parts);throw;}
    }
}
