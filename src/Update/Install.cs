using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace LiveTranslator.Updates;

internal static class Install
{
    // Update packages, the detached updater and rollback files stay on the same volume.
    internal static string NewJob(string home)
    {
        string path=Inside(home,"Backup/"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    internal static string Inside(string root,string name)
    {
        string full=Path.GetFullPath(Path.Combine(root,name));
        var relative=Path.GetRelativePath(root,full);
        if(Path.IsPathRooted(relative) || relative==".." || relative.StartsWith(".."+Path.DirectorySeparatorChar))
            throw new InvalidDataException("更新檔案超出程式資料夾。");
        for(string? p=full; p!=null && !Path.GetFullPath(root).TrimEnd('\\','/').Equals(p,StringComparison.OrdinalIgnoreCase); p=Path.GetDirectoryName(p))
            if((File.Exists(p) || Directory.Exists(p)) && File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("更新目的地含有連結，請使用一般資料夾。");
        return full;
    }

    internal static void Copy(string from,string to,bool overwrite=false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from,to,overwrite);
    }

    internal static void Extract(string zip,string dest,Module part)
    {
        using var source=File.OpenRead(zip);
        if(source.Length!=part.Size || !Convert.ToHexString(SHA256.HashData(source)).Equals(part.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(part.Title+" 的 SHA-256 不符。");
        source.Position=0;
        using var package=new ZipArchive(source,ZipArchiveMode.Read);
        var files=part.Files.ToHashSet(StringComparer.Ordinal);
        if(package.Entries.Count!=files.Count || package.Entries.Sum(e=>e.Length)!=part.Expanded)
            throw new InvalidDataException("元件檔案數或容量不符。");
        foreach(var entry in package.Entries)
        {
            if(!files.Remove(entry.FullName))throw new InvalidDataException("元件檔案清單不符。");
            string target=Inside(dest,entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target);
        }
    }

    internal static void PrepareRunner(string home,string job,Release local)
    {
        foreach(string f in local.Parts.Where(p=>p.Id is "Framework" or "Updater").SelectMany(p=>p.Files))
            Copy(Inside(home,f),Inside(job,"runner/"+f));
    }

    internal static void Apply(string home,string job,Func<bool> launch)
    {
        var old=Release.Open(home);
        var next=Release.Open(job,"manifest");
        var changes=next.ChangesFrom(old);
        if(changes.Length==0)throw new InvalidDataException("沒有可安裝的更新。");
        string stage=Inside(job,"new");
        Directory.CreateDirectory(stage);
        foreach(var part in changes)
        {
            string zip=Inside(job,part.Asset);
            Extract(zip,stage,part);
            File.Delete(zip);
        }
        foreach(string ext in new[]{"json","sig"})
            Copy(Inside(job,"manifest."+ext),Inside(stage,"version."+ext));
        Replace(home,job,old,changes,launch);
    }

    internal static void Replace(string home,string job,Release old,Module[] changes,Func<bool> launch)
    {
        string stage=Inside(job,"new"), backup=Inside(job,"previous");
        var original=old.Parts.Where(p=>changes.Any(c=>c.Id==p.Id)).SelectMany(p=>p.Files)
            .Concat(["version.json","version.sig"]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var incoming=changes.SelectMany(p=>p.Files).Concat(["version.json","version.sig"]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var touched=new List<string>();
        var existing=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var name in original.Union(incoming,StringComparer.OrdinalIgnoreCase))
        {
            string path=Inside(home,name);
            if(!File.Exists(path))continue;
            if(!original.Contains(name))throw new IOException("新檔案與現有檔案衝突，已取消安裝。");
            Copy(path,Inside(backup,name));
            existing.Add(name);
        }
        try
        {
            foreach(var name in incoming)
            {
                var target=Inside(home,name);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(Inside(stage,name),target,existing.Contains(name));
                touched.Add(name);
            }
            foreach(var name in existing.Except(incoming,StringComparer.OrdinalIgnoreCase))
            {
                File.Delete(Inside(home,name));
                touched.Add(name);
            }
            if(!launch())throw new IOException("新版未能正常啟動。");
        }
        catch(Exception failure)
        {
            var errors=new List<Exception>();
            foreach(var name in touched.AsEnumerable().Reverse())
            {
                try
                {
                    var path=Inside(home,name);
                    if(existing.Contains(name)) Copy(Inside(backup,name),path,true);
                    else File.Delete(path);
                }
                catch(Exception ex) {errors.Add(ex);}
            }
            if(errors.Count>0) throw new AggregateException("部分檔案無法還原。",errors.Prepend(failure));
            throw;
        }
    }

    internal static void StartRunner(string job)
    {
        string runner=Inside(job,"runner");
        var info=new ProcessStartInfo(Path.Combine(runner,"Updater.exe"))
            {UseShellExecute=false,WorkingDirectory=runner,CreateNoWindow=true};
        info.ArgumentList.Add(Environment.ProcessId.ToString());
        using var p=Process.Start(info) ?? throw new IOException("無法開啟更新程式。");
    }

    internal static void ClearDownloads(string job,IEnumerable<Module> parts)
    {
        foreach(var part in parts)
        {
            try {File.Delete(Inside(job,part.Asset));}
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
        }
    }
}
