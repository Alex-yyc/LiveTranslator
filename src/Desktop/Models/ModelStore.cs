using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace LiveTranslator;

internal record ImportItem(string Path, ModelSpec? Model, string Problem = "");
internal record Transfer(string Stage, long Done, long Total);

// Only the paths defined by the compiled catalog can be activated. Both the downloader
// and the offline importer stage and check every part before publishing a model.
internal sealed class ModelStore(string root, HttpClient? client = null)
{
    private static readonly HttpClient Web = new(new SocketsHttpHandler
    {
        UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(20),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = Timeout.InfiniteTimeSpan };
    private const int Block = 256 * 1024;
    public string Root { get; } = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    public static string Default(string home) => Path.GetFullPath(Path.Combine(home,"Models"));
    public static bool Same(string a, string b) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(a))
        .Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    // The default is always relative. Only explicitly selected custom paths need a preference.
    private static string Preference(string home)
    {
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Default(home).ToUpperInvariant())));
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "LiveTranslator", key[..24] + ".txt");
    }
    public static ModelStore Open(string home)
    {
        try
        {
            string file = Preference(home);
            if (File.Exists(file))
            {
                var path = File.ReadAllText(file).Trim();
                if (Path.IsPathFullyQualified(path)) return new(path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return new(Default(home));
    }

    public void SaveLocation(string home)
    {
        string file = Preference(home);
        if (Same(Root, Default(home))) { if (File.Exists(file)) File.Delete(file); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp = file + "." + Guid.NewGuid().ToString("N");
        File.WriteAllText(temp, Root);
        File.Move(temp, file, true);
    }

    public bool Writable()
    {
        try
        {
            Directory.CreateDirectory(Root);
            using var probe = new FileStream(Path.Combine(Root, ".lt-" + Guid.NewGuid().ToString("N")),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return false; }
    }

    public static List<ImportItem> Scan(string path, CancellationToken token)
    {
        var result = new List<ImportItem>();
        var found = new HashSet<string>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4,
            IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        IEnumerable<string> files = Directory.Exists(path) ? Directory.EnumerateFiles(path, "*", options) : [path];
        foreach (string file in files)
        {
            token.ThrowIfCancellationRequested();
            bool gguf = file.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase);
            if (!gguf && !Path.GetFileName(file).Equals("model.bin", StringComparison.OrdinalIgnoreCase)) continue;
            long length = ModelSpec.Length(file);
            var model = ModelCatalog.All.FirstOrDefault(m => m.Files[0].Size == length && (m.Folder.Length == 0) == gguf);
            if (model == null)
            {
                if (result.Count < 20) result.Add(new(file, null, "版本不符或檔案不完整"));
                continue;
            }
            string source = gguf ? file : Path.GetDirectoryName(file)!;
            if (!gguf && model.Files.Any(f => ModelSpec.Length(Path.Combine(source,f.Name)) != f.Size))
                result.Add(new(source, model, "缺少配套檔案或大小不符"));
            else if (found.Add(model.Id)) result.Add(new(source, model));
        }
        return result;
    }

    private string Part(ModelSpec m, ModelFile file) =>
        Path.Combine(Root, ".lt-downloads", m.Id + "-" + file.Name + ".part");
    public long Partial(ModelSpec m) => m.Files.Sum(f => Math.Clamp(ModelSpec.Length(Part(m,f)), 0, f.Size));
    public void Discard(ModelSpec m)
    {
        foreach (var f in m.Files) if (File.Exists(Part(m,f))) File.Delete(Part(m,f));
    }

    public void Remove(ModelSpec m)
    {
        // Never recursively remove an imported directory or unrelated files.
        foreach (var f in m.Files) if (File.Exists(m.FilePath(Root,f))) File.Delete(m.FilePath(Root,f));
    }

    private static void CheckSpace(string path, long bytes)
    {
        if (Path.GetPathRoot(path) is { Length: 3 } disk &&
            new DriveInfo(disk).AvailableFreeSpace < bytes)
            throw new IOException($"磁碟空間不足，需要 {ModelSpec.Format(bytes)}。");
    }

    private static FileStream Read(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read,
        Block, FileOptions.SequentialScan | FileOptions.Asynchronous);

    private static async Task VerifyPart(string path, ModelFile f, Action<long> report, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var stream = Read(path);
        if (stream.Length != f.Size) throw new InvalidDataException(f.Name + " 大小不符。");
        var buffer = new byte[Block];
        var clock = Stopwatch.StartNew();
        int n;
        while ((n = await stream.ReadAsync(buffer, token)) > 0)
        {
            hash.AppendData(buffer, 0, n);
            if (clock.ElapsedMilliseconds >= 150) { report(stream.Position); clock.Restart(); }
        }
        if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(f.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(f.Name + " 的 SHA-256 不符。請確認來源或重新下載。");
        report(f.Size);
    }

    public async Task Verify(ModelSpec m, IProgress<Transfer>? progress, CancellationToken token)
    {
        long done = 0;
        foreach (var f in m.Files)
        {
            await VerifyPart(m.FilePath(Root,f), f, p => progress?.Report(new("驗證中",done+p,m.Size)), token);
            done += f.Size;
        }
    }

    public async Task Install(ModelSpec m, string? source, IProgress<Transfer>? progress, CancellationToken token)
    {
        bool download = source == null;
        string work = Path.Combine(Root, ".lt-downloads");
        Directory.CreateDirectory(work);
        if (m.Present(Root)) throw new IOException("目的地已有模型檔案，請先驗證或移除。");
        CheckSpace(Root, m.Size - (download ? Partial(m) : 0));
        string session = Guid.NewGuid().ToString("N");
        var staged = m.Files.ToDictionary(f => f, f => download ? Part(m,f) : Path.Combine(work, session + f.Name + ".tmp"));
        try
        {
            long done = 0;
            foreach (var f in m.Files)
            {
                string target = staged[f];
                void Report(long n) => progress?.Report(new(download ? "下載中" : "匯入中", done+n,m.Size));
                if (download)
                {
                    try { await Download(m.Url(f), f, target, Report, token); }
                    catch (InvalidDataException) { File.Delete(target); throw; }
                }
                else
                {
                    string input = m.Folder.Length==0 ? source! : Path.Combine(source!,f.Name);
                    await using var stream = Read(input);
                    if (stream.Length!=f.Size) throw new InvalidDataException(f.Name + " 大小不符。");
                    await Copy(stream,target,0,f.Size,Report,token,false);
                }
                done += f.Size;
            }
            done = 0;
            foreach (var f in m.Files)
            {
                try
                {
                    await VerifyPart(staged[f],f,n=>progress?.Report(new("驗證中",done+n,m.Size)),token);
                }
                catch (InvalidDataException) { File.Delete(staged[f]); throw; }
                done += f.Size;
            }
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.Combine(Root,m.Folder));
            var moved = new List<ModelFile>();
            try
            {
                foreach (var f in m.Files)
                {
                    File.Move(staged[f],m.FilePath(Root,f));
                    moved.Add(f);
                }
            }
            catch
            {
                foreach (var f in moved) File.Move(m.FilePath(Root,f),staged[f]);
                throw;
            }
        }
        finally
        {
            if (!download)
                foreach (var temp in staged.Values)
                    if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private async Task Download(Uri url, ModelFile f, string target, Action<long> report, CancellationToken token)
    {
        long offset = Math.Max(0,ModelSpec.Length(target));
        if (offset == f.Size) { report(offset); return; }
        if (offset > f.Size) { File.Delete(target); offset=0; }
        using var request = new HttpRequestMessage(HttpMethod.Get,url);
        if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset,null);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        using var response = await (client ?? Web).SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        timeout.CancelAfter(Timeout.Infinite);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode == HttpStatusCode.OK) offset = 0; // Server ignored Range. Replace, never append.
        else if (response.StatusCode != HttpStatusCode.PartialContent ||
            response.Content.Headers.ContentRange is not { Unit:"bytes" } range ||
            range.From != offset || range.Length != f.Size || range.To != f.Size-1)
            throw new InvalidDataException("伺服器回傳的續傳位置不符。請重新下載。");
        if (response.Content.Headers.ContentLength is long len && len != f.Size-offset)
            throw new InvalidDataException("伺服器回傳的檔案大小不符。");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        await Copy(stream,target,offset,f.Size,report,token,true);
    }

    private static async Task Copy(Stream input,string target,long offset,long size,Action<long> report,
                                   CancellationToken token,bool network)
    {
        await using var output = new FileStream(target, offset>0 ? FileMode.Append : FileMode.Create,
            FileAccess.Write,FileShare.Read,Block,FileOptions.Asynchronous);
        if (output.Position != offset) throw new IOException("暫存檔已變更，請重試。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        var clock = Stopwatch.StartNew();
        var buf = new byte[Block];
        bool first=true;
        report(offset);
        while (offset < size)
        {
            if (network) timeout.CancelAfter(TimeSpan.FromSeconds(45));
            int n = await input.ReadAsync(buf.AsMemory(0,(int)Math.Min(buf.Length,size-offset)),timeout.Token);
            if (n == 0) throw new EndOfStreamException("檔案傳輸中斷，請稍後重試。");
            await output.WriteAsync(buf.AsMemory(0,n),token);
            offset += n;
            if (first || clock.ElapsedMilliseconds >= 150) { report(offset); clock.Restart(); first=false; }
        }
        await output.FlushAsync(token);
        report(offset);
    }
}
