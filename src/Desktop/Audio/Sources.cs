using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LiveTranslator.Audio;

internal sealed record SoundApp(int Id, long Born, string Name, string Detail, bool Playing, string IconPath)
{
    public bool HasSharedAudio => Name is "Chrome" or "Edge" or "Firefox" or "Brave" or "Opera";
}

internal static class Sources
{
    // Resolve browser renderer processes to their owning app to avoid double capture.
    private static readonly Dictionary<string,string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"]="Chrome",["msedge"]="Edge",["firefox"]="Firefox",["brave"]="Brave",
        ["zoom"]="Zoom",["ms-teams"]="Teams",["teams"]="Teams",["opera"]="Opera",
        ["obs64"]="OBS Studio",["msedgewebview2"]="WebView2",["vlc"]="VLC",
        ["ApplicationFrameHost"]="Windows 應用程式",["Spotify"]="Spotify",["wmplayer"]="Media Player"
    };

    public static List<SoundApp> List()
    {
        var sessions = PlaybackPids();
        var result = new Dictionary<int, SoundApp>();
        var tree = ProcessTree();
        int desktop = Process.GetCurrentProcess().SessionId;
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id == Environment.ProcessId || p.SessionId != desktop || p.Id <= 0) continue;
                    string title = p.MainWindowTitle;
                    if (!sessions.Contains(p.Id) && string.IsNullOrWhiteSpace(title)) continue;
                    int pid = p.Id;
                    var visited = new HashSet<int>();
                    while (visited.Add(pid) && tree.TryGetValue(pid, out var node) && tree.TryGetValue(node.Parent, out var parent)
                        && parent.Name == node.Name && !visited.Contains(node.Parent))
                    {
                        // Only ascend within the same executable family.
                        pid = node.Parent;
                    }
                    if(pid == Environment.ProcessId) continue;
                    using var root = Process.GetProcessById(pid);
                    string exe = root.ProcessName;
                    if (exe is "ShellExperienceHost" or "StartMenuExperienceHost" or "SearchHost" or "TextInputHost") continue;
                    string label = Labels.GetValueOrDefault(exe,exe);
                    long created = root.StartTime.ToFileTimeUtc();
                    string file = "";
                    try { file = root.MainModule?.FileName ?? ""; } catch { }
                    bool playing = sessions.Contains(p.Id);
                    if(result.TryGetValue(pid, out var other))
                    {
                        playing |= other.Playing;
                        if(title.Length == 0) title = other.Detail;
                        else if (other.Detail.Length > 0 && title != other.Detail) title = "多個視窗共用音訊";
                    }
                    result[pid] = new(pid, created, label, title, playing, file);
                }
                catch (Exception e) when (e is InvalidOperationException or ArgumentException
                    or System.ComponentModel.Win32Exception or NotSupportedException) { }
            }
        }
        return result.Values.OrderByDescending(s=>s.Playing)
            .ThenByDescending(s=>s.Name is "Zoom" or "Teams" or "Chrome" or "Edge")
            .ThenBy(s=>s.Name).ToList();
    }

    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    private struct Entry
    {
        public uint Size, Usage;
        public int Pid;
        public nint Heap;
        public uint Module, Threads;
        public int Parent, Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=260)] public string File;
    }
    [DllImport("kernel32.dll")] private static extern nint CreateToolhelp32Snapshot(uint flags,uint pid);
    [DllImport("kernel32.dll")] private static extern bool Process32FirstW(nint snap, ref Entry entry);
    [DllImport("kernel32.dll")] private static extern bool Process32NextW(nint snap, ref Entry entry);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint obj);

    private static Dictionary<int,(int Parent,string Name)> ProcessTree()
    {
        Dictionary<int,(int,string)> tree = [];
        var snap = CreateToolhelp32Snapshot(2,0);
        if (snap == -1) return tree;
        try
        {
            var entry = new Entry { Size=(uint)Marshal.SizeOf<Entry>() };
            if(Process32FirstW(snap,ref entry))
                do { tree[entry.Pid]=(entry.Parent,entry.File.ToLowerInvariant()); }
                while(Process32NextW(snap,ref entry));
            return tree;
        }
        finally { CloseHandle(snap); }
    }

    // Query audio session metadata on all active output devices. No samples are read.
    private static HashSet<int> PlaybackPids()
    {
        var pids = new HashSet<int>();
        var objects = new Stack<object>();
        T Hold<T>(T instance) where T:class { objects.Push(instance); return instance; }
        try
        {
            var devices=Hold((IDevices)Activator.CreateInstance(Type.GetTypeFromCLSID(
                new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!);
            devices.Endpoints(0,1,out var list);
            Hold(list).Count(out int count);
            for (int i=0; i<count; i++)
            {
                list.Item(i,out var endpoint);
                Guid iid=typeof(ISessions).GUID;
                object manager;
                try { Hold(endpoint).Activate(ref iid,23,0,out manager); }
                catch (Exception e) when (e is COMException or UnauthorizedAccessException) {continue;}
                ((ISessions)Hold(manager)).Enumerate(out var sessions);
                Hold(sessions).Count(out int total);
                for(int j=0; j<total; j++)
                {
                    sessions.Item(j,out var item);
                    var session=(IControl2)Hold(item);
                    session.State(out var state);
                    if (state!=1) continue;
                    session.Pid(out var pid);
                    if(pid>0) pids.Add(pid);
                }
            }
        }
        catch(COMException) { } // e.g. a disconnected Bluetooth headset
        catch(UnauthorizedAccessException) { } // still offer visible windows
        catch(InvalidCastException) { }
        finally { foreach(var obj in objects) Marshal.ReleaseComObject(obj); }
        return pids;
    }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevices { void Endpoints(int flow, int flags, out IDeviceList list); }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceList { void Count(out int count); void Item(int index,out IDevice endpoint); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice { void Activate(ref Guid iid,int context,nint activation,[MarshalAs(UnmanagedType.IUnknown)] out object result); }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessions { void Control(); void Simple(); void Enumerate(out ISessionList list); }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionList { void Count(out int count); void Item(int index, [MarshalAs(UnmanagedType.IUnknown)] out object item); }
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IControl2
    {
        void State(out int state);
        void Display(); void SetDisplay(); void Icon(); void SetIcon();
        void Group(); void SetGroup(); void Register(); void Unregister();
        void Identifier(); void Instance();
        void Pid(out int pid);
    }
}
