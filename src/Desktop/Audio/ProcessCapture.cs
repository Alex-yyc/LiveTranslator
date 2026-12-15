using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LiveTranslator.Audio;

// One MTA thread owns one WASAPI client, from activation through final release.
// There is deliberately no endpoint/desktop loopback fallback.
internal sealed class ProcessCapture(int processId, long startTime, Action<byte[]> frame,
    Action<Exception> onFailure) : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly ManualResetEventSlim done = new(false);
    private float peak;
    private bool started;

    public float TakePeak() => Interlocked.Exchange(ref peak, 0);

    public void Start()
    {
        if (started) throw new InvalidOperationException();
        started = true;
        var worker = new Thread(Run) { Name = $"Audio {processId}", IsBackground = true };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
    }

    public void Dispose()
    {
        stop.Cancel();
        if (started && !done.Wait(500)) return;
        stop.Dispose();
        done.Dispose();
    }

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    private static unsafe IAudioClient Activate(int pid)
    {
        // PROPVARIANT VT_BLOB: type, size and pointer to AUDIOCLIENT_ACTIVATION_PARAMS.
        var activation = stackalloc int[] { 1, pid, 0 }; // include only target and children
        var variant = new Blob { Type=65, Size=12, Data=(nint)activation };
        var completion = new ActivationHandler();
        Guid iid = typeof(IAudioClient).GUID;
        Check(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", ref iid,
            ref variant, completion, out var operation));
        try
        {
            return completion.Result.Task.WaitAsync(TimeSpan.FromSeconds(6)).GetAwaiter().GetResult();
        }
        finally
        {
            GC.KeepAlive(completion);
            Marshal.ReleaseComObject(operation);
        }
    }

    private void Run()
    {
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        using var ready = new AutoResetEvent(false);
        try
        {
            using var source = Process.GetProcessById(processId);
            if (source.StartTime.ToFileTimeUtc() != startTime || source.HasExited)
                throw new InvalidOperationException("來源已關閉");
            client = Activate(processId);
            if (stop.IsCancellationRequested) return;
            var format = new WaveFormat { Tag=1, Channels=1, Rate=16000, BytesPerSecond=32000, Align=2, Bits=16 };
            const uint loopback = 0x20000, events = 0x40000, convert = 0x80000000;
            Check(client.Initialize(0, loopback | events | convert, 0, 0, ref format, 0));
            Guid iid = typeof(IAudioCaptureClient).GUID;
            Check(client.GetService(ref iid, out var service));
            capture = (IAudioCaptureClient)service;
            Check(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()));
            Check(client.Start());
            WaitHandle[] handles = [stop.Token.WaitHandle, ready];
            // Hold a handle to the original process and check for exit even during silence.
            long checkedAt = 0;
            while (!stop.IsCancellationRequested)
            {
                int signal = WaitHandle.WaitAny(handles, 100);
                if (signal == 0) break;
                long now = Environment.TickCount64;
                if (now - checkedAt >= 300)
                {
                    if (source.HasExited) throw new InvalidOperationException("來源已關閉");
                    checkedAt = now;
                }
                if (signal == WaitHandle.WaitTimeout)
                {
                    // Some players turn off rendering instead of sending silence.
                    // Complete the last utterance even when no more events arrive.
                    if (now - lastPacket >= 180 && tailFrames > 0)
                    {
                        Push(0, 512, true);
                        tailFrames--;
                    }
                    continue;
                }
                while (!stop.IsCancellationRequested)
                {
                    Check(capture.GetNextPacketSize(out uint next));
                    if (next == 0) break;
                    int hr = capture.GetBuffer(out var data, out var count, out uint flags, 0, 0);
                    if (hr == 0x08890001) break; // AUDCLNT_S_BUFFER_EMPTY
                    Check(hr);
                    try
                    {
                        Push(data, checked((int)count), (flags & 2) != 0);
                        lastPacket = now;
                        tailFrames = 20;
                    }
                    finally { Check(capture.ReleaseBuffer(count)); }
                }
            }
        }
        catch (Exception ex) { if (!stop.IsCancellationRequested) onFailure(ex); }
        finally
        {
            client?.Stop();
            if (capture is not null) Marshal.ReleaseComObject(capture);
            if (client is not null) Marshal.ReleaseComObject(client);
            done.Set();
        }
    }

    private long lastPacket;
    private int tailFrames;
    private int used;
    private byte[] chunk = new byte[1024]; // 512 signed 16-bit mono samples = 32 ms at 16 kHz

    private void Push(nint data, int samples, bool silent)
    {
        int bytes = samples * 2, offset = 0;
        while (offset < bytes)
        {
            int n = Math.Min(bytes - offset, chunk.Length - used);
            if (!silent) Marshal.Copy(data + offset, chunk, used, n);
            used += n;
            offset += n;
            if (used != chunk.Length) continue;
            int maximum = 0;
            foreach (short value in MemoryMarshal.Cast<byte,short>(chunk))
                maximum = Math.Max(maximum, Math.Abs((int)value));
            float level = maximum / 32768f;
            if (level > Volatile.Read(ref peak)) Volatile.Write(ref peak, level);
            frame(chunk);
            chunk = new byte[1024];
            used = 0;
        }
    }

    [StructLayout(LayoutKind.Explicit, Size=24)]
    private struct Blob
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public uint Size;
        [FieldOffset(16)] public nint Data;
    }

    [DllImport("Mmdevapi.dll", ExactSpelling=true, CharSet=CharSet.Unicode)]
    private static extern int ActivateAudioInterfaceAsync(string device, ref Guid iid, ref Blob args,
        [MarshalAs(UnmanagedType.Interface)] IActivationHandler handler, out IActivationOperation operation);
}

[StructLayout(LayoutKind.Sequential, Pack=2)]
internal struct WaveFormat
{
    public ushort Tag, Channels;
    public uint Rate, BytesPerSecond;
    public ushort Align, Bits, ExtraSize;
}

[ComVisible(true), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
public interface IActivationHandler
{
    [PreserveSig] int ActivateCompleted(IActivationOperation op);
}

[ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IActivationOperation
{
    [PreserveSig] int GetActivateResult(out int hr, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class ActivationHandler : IActivationHandler
{
    internal TaskCompletionSource<IAudioClient> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int ActivateCompleted(IActivationOperation op)
    {
        try
        {
            Marshal.ThrowExceptionForHR(op.GetActivateResult(out var hr, out var instance));
            Marshal.ThrowExceptionForHR(hr);
            Result.TrySetResult((IAudioClient)instance);
        }
        catch (Exception ex) { Result.TrySetException(ex); }
        return 0;
    }
}

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient
{
    [PreserveSig] int Initialize(int shareMode, uint flags, long duration, long period, ref WaveFormat format, nint session);
    [PreserveSig] int GetBufferSize(out uint frames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out uint frames);
    [PreserveSig] int IsFormatSupported(int mode, nint format, nint closest);
    [PreserveSig] int GetMixFormat(out nint format);
    [PreserveSig] int GetDevicePeriod(out long def, out long min);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(nint handle);
    [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
}

[ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioCaptureClient
{
    [PreserveSig] int GetBuffer(out nint data, out uint frames, out uint flags, nint devicePos, nint timestamp);
    [PreserveSig] int ReleaseBuffer(uint frames);
    [PreserveSig] int GetNextPacketSize(out uint frames);
}
