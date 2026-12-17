using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;

namespace LiveTranslator;

internal sealed record Reply(string Kind, int Generation = 0, int Pid = 0, long Start = 0,
    long End = 0, bool Final = false, string Language = "", string Original = "", string Chinese = "",
    string Device = "", string Error = "", int Quality = 0, string Accelerator = "",
    string Fallback = "", int TranslationMs = 0, string Stage = "");

internal sealed class EngineClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive=true };
    private readonly CancellationTokenSource lifetime = new();
    private readonly Channel<byte[]> packets = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(256)
        { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private Process? child;
    private SafeFileHandle? job;
    private int disposed;
    private int lost;
    public bool HadDrops => Interlocked.Exchange(ref lost, 0) > 0;

    public static string? CheckInstallation(string home, int mode, string? modelRoot=null, int quality=0)
    {
        foreach (string file in new[] { "Runtime/python.exe", "Engine/worker.pyc","Engine/translation.pyc",
            "Engine/inference.pyc", "Engine/streaming.pyc", "Backend/llama-server.exe",
            "Backend/llama-server-impl.dll", "Backend/llama.dll","Backend/ggml.dll" })
            if (!File.Exists(Path.Combine(home, file))) return file;
        foreach (var model in ModelCatalog.Required(mode,quality))
            if (!model.Complete(modelRoot ?? Path.Combine(home,"Models"))) return model.Name;
        return null;
    }

    public async Task RunAsync(string home, bool cpu, Action<Reply> notify, string? modelRoot=null)
    {
        var token = lifetime.Token;
        var info = new ProcessStartInfo(Path.Combine(home, "Runtime", "python.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = home,
            RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        foreach (string arg in new[] { "-B", "-X", "utf8", Path.Combine(home, "Engine", "worker.pyc") })
            info.ArgumentList.Add(arg);
        if (cpu) info.ArgumentList.Add("--cpu");
        if (modelRoot!=null)
        {
            info.ArgumentList.Add("--models");
            info.ArgumentList.Add(Path.GetFullPath(modelRoot));
        }
        child = Process.Start(info) ?? throw new IOException("無法啟動離線引擎");
        job = GroupWithDescendants(child);
        // Drain, never persist model-library messages.
        _ = child.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
        var reader = ReadAsync(child.StandardOutput.BaseStream, notify, token);
        var writer = WriteAsync(child.StandardInput.BaseStream, token);
        await await Task.WhenAny(reader, writer).ConfigureAwait(false);
    }

    public void Configure(int generation, int mode, int quality=0, bool standardVerified=true)
    {
        var command=Pack(0, generation, mode, null);
        BitConverter.TryWriteBytes(command.AsSpan(20), quality);
        command[24]=(byte)(standardVerified?0:1);
        if (!packets.Writer.TryWrite(command))
            throw new IOException("引擎忙碌");
    }

    public void Feed(int pid, int generation, int mode, byte[]? data)
    {
        if (!packets.Writer.TryWrite(Pack(pid, generation, mode, data)))
            Interlocked.Increment(ref lost);
    }

    private static byte[] Pack(int pid, int generation, int mode, byte[]? samples)
    {
        var data = new byte[1044]; // little-endian Windows x64
        BitConverter.TryWriteBytes(data.AsSpan(), pid);
        BitConverter.TryWriteBytes(data.AsSpan(4), generation);
        BitConverter.TryWriteBytes(data.AsSpan(8), mode);
        BitConverter.TryWriteBytes(data.AsSpan(12), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        samples?.CopyTo(data, 20);
        return data;
    }

    private async Task WriteAsync(Stream stream, CancellationToken token)
    {
        await foreach (var packet in packets.Reader.ReadAllAsync(token).ConfigureAwait(false))
            await stream.WriteAsync(packet, token).ConfigureAwait(false);
    }

    private static async Task ReadAsync(Stream stream, Action<Reply> notify, CancellationToken token)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen:true);
        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            if (JsonSerializer.Deserialize<Reply>(line, Json) is { } msg)
                notify(msg);
        }
    }

    // Attach the worker before sending its first control frame. Windows closes the
    // job if the UI exits unexpectedly, also reclaiming the model's GPU allocation.
    private static SafeFileHandle? GroupWithDescendants(Process worker)
    {
        var handle=CreateJobObjectW(0, null);
        var limits = new JobLimits { Flags=0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if (!handle.IsInvalid && SetInformationJobObject(handle, 9, ref limits,
                (uint)Marshal.SizeOf<JobLimits>()) && AssignProcessToJobObject(handle,worker.Handle))
            return handle;
        handle.Dispose();
        return null; // Some hosts restrict nested jobs. Dispose still kills the process tree.
    }

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION for our x64 target.
    [StructLayout(LayoutKind.Explicit, Size=144)]
    private struct JobLimits { [FieldOffset(16)] public uint Flags; }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    private static extern SafeFileHandle CreateJobObjectW(nint attributes, string? name);
    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(SafeFileHandle handle, int type, ref JobLimits limits, uint size);
    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, nint process);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        packets.Writer.TryComplete();
        lifetime.Cancel();
        try
        {
            if (job!=null) job.Dispose();
            else if (child is { HasExited:false }) child.Kill(entireProcessTree:true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        catch (AggregateException) { }
        child?.Dispose();
        lifetime.Dispose();
    }
}
