using System.Diagnostics;
using System.IO;
using System.Windows;
using LiveTranslator.Audio;

namespace LiveTranslator;

public partial class MainWindow
{
    internal MainWindow(string root):this()
    {
        home=root;
        ShowInTaskbar=false;
        ShowActivated=false;
        Opacity=0;
        WindowStartupLocation=WindowStartupLocation.Manual;
        Left=SystemParameters.VirtualScreenLeft-3000;
        Top=SystemParameters.VirtualScreenTop-3000;
    }

    private async Task Until(Func<bool> condition, int seconds=30)
    {
        var w=Stopwatch.StartNew();
        while(!condition())
        {
            if(w.Elapsed.TotalSeconds>seconds)
                throw new TimeoutException($"State {state}, warning: {warning}, captions {history.Lines.Count}");
            await Task.Delay(50);
        }
    }

    public async Task SessionCheck()
    {
        await Until(()=>!Manager.Scanning && Manager.Ready);
        await Until(()=> !refreshing);
        if(warning!="")throw new Exception("Failed source list");
        Console.WriteLine("Initial sources (count only) "+tiles.Count);
        var helper=Path.GetFullPath("tests/bin/Debug/net10.0-windows/Checks.exe");
        using var player=Process.Start(new ProcessStartInfo(helper,"emit en"){
            UseShellExecute=false,RedirectStandardInput=true,CreateNoWindow=true})!;
        try
        {
            var synthetic=new SoundApp(player.Id,player.StartTime.ToFileTimeUtc(),"Test player","English",false,helper);
            var tile=MakeTile(synthetic,false);
            tiles.Add(player.Id,tile);
            AppList.Children.Insert(0,tile.Box);
            tile.Box.IsChecked=true;
            if(!Go.IsEnabled)throw new Exception("Start disabled");
            overlay=new Overlay{Opacity=0,WindowStartupLocation=WindowStartupLocation.Manual,Left=Left,Top=Top};
            overlay.Back+=HideOverlay;
            StartPause(Go,new RoutedEventArgs());
            await Until(()=>state==Phase.Listening && overlay.IsVisible, StartupSeconds+5);
            await Task.Delay(400);
            player.StandardInput.WriteLine("play");
            await Until(()=>history.Lines.Any(x=>x.Final));
            if(history.Lines.Count!=1 || !history.Lines[0].Chinese.Contains("會議"))
                throw new Exception("Unexpected subtitle");
            Console.WriteLine(hardware+" "+history.Lines[0].Chinese);
            Console.WriteLine(Metrics.Text+" "+Vram.Text);
            if (translationMs<=0 || !Metrics.Text.Contains($"{translationMs} ms") || !Vram.Text.Contains("GiB"))
                throw new Exception($"Missing GPU telemetry or translation time ({translationMs} ms)");
            foreach (var button in new[]{HighMode,HybridMode,StandardMode})
            {
                int next=generation+1;
                button.IsChecked=true;
                await Until(()=>state==Phase.Listening && generation>=next, StartupSeconds+5);
                if(button.IsChecked!=true || history.Lines.Count!=1 || streams.Count!=1 || warning!="")
                    throw new Exception("Profile change or caption retention failed: "+warning);
                Console.WriteLine("PASS "+ModelHint.Text);
            }
            ToggleOverlay(FloatButton,new RoutedEventArgs());
            if(overlay.IsVisible || history.Lines.Count!=1)throw new Exception("Mode switch cleared history");
            StartPause(Go,new RoutedEventArgs());
            if(state!=Phase.Paused || streams.Count>0 || history.Lines.Count!=1)
                throw new Exception("Pause");
            Japanese.IsChecked=true;
            StartPause(Go,new RoutedEventArgs());
            await Until(()=>state==Phase.Listening);
            Auto.IsChecked=true;
            await Until(()=>state==Phase.Listening && Mode==2);
            if(history.Lines.Count!=1)throw new Exception("Language change lost transcript");
            player.StandardInput.Close();
            await Until(()=>state==Phase.Paused && streams.Count==0);
            End();
            if(history.Lines.Count!=0 || engine!=null || overlay.IsVisible || streams.Count>0)
                throw new Exception("Meeting resources leaked");
            Console.WriteLine("PASS overlay / pause / resume / language switch / source exit / clear");
        }
        finally
        {
            if(!player.HasExited)player.StandardInput.Close();
        }
    }
}
