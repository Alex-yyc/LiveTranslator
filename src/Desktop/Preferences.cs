using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LiveTranslator;

internal record WindowLayout(double X,double Y,double Width,double Height,bool Maximized)
{
    internal static WindowLayout? Capture(Window w)
    {
        var r=w.WindowState==WindowState.Normal ? new Rect(w.Left,w.Top,w.Width,w.Height) : w.RestoreBounds;
        if(r.IsEmpty || !double.IsFinite(r.X+r.Y+r.Width+r.Height))return null;
        return new(r.X,r.Y,r.Width,r.Height,w.WindowState==WindowState.Maximized);
    }
    internal void Apply(Window w)
    {
        if(!double.IsFinite(X+Y+Width+Height) || Width<w.MinWidth || Height<w.MinHeight)return;
        var visible=SystemParameters.WorkArea;
        var virtualScreen=new Rect(SystemParameters.VirtualScreenLeft,SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,SystemParameters.VirtualScreenHeight);
        var rect=new Rect(X,Y,Width,Height);
        if(!virtualScreen.Contains(new Rect(X,Y,Math.Min(Width,180),40)))
            rect=new Rect(visible.Left+8,visible.Top+8,Math.Min(Width,visible.Width),Math.Min(Height,visible.Height));
        w.WindowStartupLocation=WindowStartupLocation.Manual;
        w.Width=Math.Min(rect.Width,virtualScreen.Width);
        w.Height=Math.Min(rect.Height,virtualScreen.Height);
        w.Left=rect.Left;w.Top=rect.Top;
        if(Maximized)w.WindowState=WindowState.Maximized;
    }
}

internal sealed record Preferences
{
    public bool Remember {get;init;}=true;
    public bool Positions {get;init;}=true;
    public int Language {get;init;}
    public int Quality {get;init;}
    public bool Cpu {get;init;}
    public bool Bilingual {get;init;}=true;
    public bool AutoFloat {get;init;}=true;
    public bool FloatBilingual {get;init;}=true;
    public int Font {get;init;}=24;
    public double Opacity {get;init;}=92;
    public WindowLayout? Main {get;init;}
    public WindowLayout? Overlay {get;init;}
    private static string FileName(string home)=>Path.Combine(home,"Settings","preferences.json");
    private static string Fallback(string home)
    {
        string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(home).TrimEnd('\\').ToUpperInvariant())));
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LiveTranslator","Settings",hash[..24]+".json");
    }

    internal static Preferences Load(string home)
    {
        try
        {
            foreach(var path in new[]{FileName(home),Fallback(home)}.OrderByDescending(File.GetLastWriteTimeUtc))
            {
                if(!File.Exists(path) || new FileInfo(path).Length>32768)continue;
                var p=JsonSerializer.Deserialize<Preferences>(File.ReadAllBytes(path));
                if(p==null)continue;
                return p with {Language=Math.Clamp(p.Language,0,2),Quality=p.Cpu?0:Math.Clamp(p.Quality,0,2),
                    Font=Math.Clamp(p.Font,16,48),Opacity=Math.Clamp(p.Opacity,15,100)};
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    internal bool Save(string home)
    {
        var data=JsonSerializer.SerializeToUtf8Bytes(this);
        foreach(string path in new[]{FileName(home),Fallback(home)})
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                File.WriteAllBytes(temp,data);
                File.Move(temp,path,true);
                return true;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        }
        return false;
    }
}

public partial class Overlay
{
    internal void LoadPreferences(Preferences p)
    {
        if(p.Positions)p.Overlay?.Apply(this);
        if(!p.Remember)return;
        size=p.Font;bilingual=p.FloatBilingual;
        LanguageToggle.Content=bilingual?"雙語":"繁中";
        Alpha.Value=p.Opacity;
        Paint();
    }

    internal Preferences CapturePreferences(Preferences p)=>p with
    {
        Font=size,FloatBilingual=bilingual,Opacity=Alpha.Value,Overlay=WindowLayout.Capture(this)
    };
}

public partial class MainWindow
{
    private Preferences defaults=new();

    private void LoadPreferences()
    {
        defaults=Preferences.Load(home);
        Settings.Initialize(home,defaults);
        if(defaults.Positions)defaults.Main?.Apply(this);
        if(defaults.Remember)
        {
            if(defaults.Language==1) Japanese.IsChecked=true;
            if(defaults.Language==2) Auto.IsChecked=true;
            if(defaults.Quality==1) HighMode.IsChecked=true;
            if(defaults.Quality==2) HybridMode.IsChecked=true;
            CpuOnly.IsChecked=defaults.Cpu;
            if(!defaults.Bilingual)ChineseOnly.IsChecked=true;
        }
        autoFloat=defaults.AutoFloat;
    }

    internal bool SavePreferences()
    {
        var data=overlay?.CapturePreferences(defaults)??defaults;
        if(!Settings.SaveChoices)data=new Preferences {Overlay=data.Overlay};
        else data=data with {Language=Mode,Quality=Quality,Cpu=CpuOnly.IsChecked==true,Bilingual=WindowBilingual};
        return (data with {Remember=Settings.SaveChoices,Positions=Settings.SavePositions,
            AutoFloat=Settings.OpenOverlay,Main=Settings.SavePositions?WindowLayout.Capture(this):null,
            Overlay=Settings.SavePositions?data.Overlay:null}).Save(home);
    }
}
