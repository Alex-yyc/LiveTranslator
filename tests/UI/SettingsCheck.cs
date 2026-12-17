using System.IO;
using System.Windows;
using LiveTranslator.Updates;

namespace LiveTranslator;

public partial class MainWindow
{
    internal static async Task UpgradeCheck()
    {
        // Use only copies of the signed files involved in this specific 1.3.1 → 1.3.2 update.
        var old = Path.GetFullPath("dist/LiveTranslator-1.3.1");
        var expected = Path.GetFullPath("dist/LiveTranslator-1.3.2");
        var bundle = Path.GetFullPath("dist/LiveTranslator-Update-1.3.2.zip");
        var temp = Directory.CreateTempSubdirectory("LiveTranslator-UpgradeCheck-");
        string home = temp.FullName;
        try
        {
            var previous = Release.Open(old);
            var client = new UpdateClient();
            var files = previous.Parts.Where(p=>p.Id is "App" or "Engine" or "Framework" or "Updater")
                .SelectMany(p=>p.Files).Concat(["version.json","version.sig"]);
            foreach(string f in files)
                Install.Copy(Install.Inside(old, f), Install.Inside(home, f));
            foreach(string folder in new[]{"Settings","Models"})
                File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(home, folder)).FullName,"keep"),"keep");
            var plan = await client.Check(home, default, bundle);
            if (!plan.Changes.Select(p=>p.Id).Order().SequenceEqual(["App","Engine"]))
                throw new Exception("Unexpected update modules");
            string task = await client.Stage(home, plan, null, default);
            Install.Apply(home, task, ()=>Release.Open(home).Version == "1.3.2");
            foreach (string f in plan.Changes.SelectMany(p=>p.Files))
                if(!File.ReadAllBytes(Install.Inside(home,f)).SequenceEqual(File.ReadAllBytes(Install.Inside(expected,f))))
                    throw new Exception("Updated file differs from the full build");
            if ((await client.Check(home,default,bundle)).Changes.Length != 0 ||
                Release.Open(Path.Combine(task,"previous")).Version != "1.3.1" ||
                new[]{"Models","Settings"}.Any(folder=>File.ReadAllText(Path.Combine(home,folder,"keep"))!="keep"))
                throw new Exception("Updated version, backup or user data mismatch");
            Console.WriteLine("PASS signed 1.3.1 to 1.3.2 import / identical App and Engine / backup / models / settings");
        }
        finally { temp.Delete(true); }
    }

    internal void SettingsCheck()
    {
        var dir=Path.GetFullPath("dist/LiveTranslator-1.3.2");
        var part=Release.Open(dir);
        if(part.Parts.Length!=6 || part.Version!=SettingsPage.Current)throw new Exception("Version mismatch");
        string zip=Path.GetFullPath("dist/LiveTranslator-Update-1.3.2.zip");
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
