using System.IO;
using System.Windows;
using LiveTranslator.Updates;

namespace LiveTranslator;

public partial class MainWindow
{
    internal void SettingsCheck()
    {
        var dir=Path.GetFullPath("dist/LiveTranslator-1.3.1");
        var part=Release.Open(dir);
        if(part.Parts.Length!=6 || part.Version!=SettingsPage.Current)throw new Exception("Version mismatch");
        string zip=Path.GetFullPath("dist/LiveTranslator-Update-1.3.1.zip");
        var client=new UpdateClient();
        var result=Task.Run(()=>client.Check(dir,default,zip)).GetAwaiter().GetResult();
        if(result.Bytes!=0 || result.Changes.Length!=0)throw new Exception("Already installed");
        SettingsTab.IsChecked=true;
        if(Settings.Visibility!=Visibility.Visible || LivePage.Visibility!=Visibility.Collapsed ||
           Manager.Visibility!=Visibility.Collapsed || !Settings.Action.IsEnabled || !Settings.Import.IsEnabled ||
           Settings.Status.Text.Contains("找不到"))throw new Exception("Settings navigation or signed setup");
        VisualCheck.Render(this,"settings");
        Width=MinWidth;Height=MinHeight;
        VisualCheck.Render(this,"settings-small");
        if(Settings.ActualWidth<800)throw new Exception("Settings size");
        var tmp=Directory.CreateDirectory(Path.GetFullPath(".tools/prefs-"+Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var sample=new Preferences {Language=2,Quality=2,AutoFloat=false,Bilingual=false,
                Font=38,Opacity=31,FloatBilingual=false,Main=new(40,45,1000,700,false),Overlay=new(10,35,745,200,false)};
            if(!sample.Save(tmp) || Preferences.Load(tmp)!=sample)throw new Exception("Saved settings mismatch");
            var overlay=new Overlay();
            overlay.LoadPreferences(Preferences.Load(tmp));
            var back=overlay.CapturePreferences(new());
            if(back.Font!=38 || back.Opacity!=31 || back.FloatBilingual || back.Overlay?.Width!=745)throw new Exception("Floating settings");
            File.WriteAllText(Path.Combine(tmp,"Settings/preferences.json"),"{bad");
            if(Preferences.Load(tmp)!=new Preferences())throw new Exception("Repair corrupt preferences");
            Console.WriteLine("PASS signed baseline / same version offline package / settings layout, storage, overlay and defaults");
        }
        finally {Directory.Delete(tmp,true);}
    }
}
