using System.Runtime.InteropServices;

namespace LiveTranslator;

// Read the whole first NVIDIA adapter, including Zoom/OBS and the desktop.
// NVML comes with the display driver. Its absence must not prevent translation.
internal static class GpuMemory
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Memory { public ulong Total, Free, Used; }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out nint device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetMemoryInfo(nint device, out Memory memory);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll")] private static extern int nvmlShutdown();

    public static async Task Monitor(Action<string> update, CancellationToken cancel)
    {
        const double GiB=1024d*1024*1024;
        try
        {
            if (nvmlInit_v2()!=0) return;
            try
            {
                if (nvmlDeviceGetHandleByIndex_v2(0, out var card)!=0) return;
                while(!cancel.IsCancellationRequested)
                {
                    update(nvmlDeviceGetMemoryInfo(card,out var m)==0 && m.Total!=0
                        ? $"顯存 {m.Used/GiB:0.0} / {m.Total/GiB:0.0} GiB"
                        : "顯存 —");
                    await Task.Delay(1500, cancel).ConfigureAwait(false);
                }
            }
            finally { nvmlShutdown(); }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
    }
}
