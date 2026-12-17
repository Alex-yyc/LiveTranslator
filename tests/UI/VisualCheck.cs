using LiveTranslator.Audio;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace LiveTranslator;

public partial class MainWindow
{
    public async Task ModelPageCheck()
    {
        ModelsTab.IsChecked=true;
        var temp=Directory.CreateDirectory(Path.GetFullPath(".tools/empty-"+Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            await Manager.InitializeAsync(temp);
            if(Manager.Ready || !Go.IsEnabled || GoText.Text!="前往模型管理")throw new Exception("Missing model route");
            VisualCheck.Render(this,"models-empty");
            LiveTab.IsChecked=true;
            StartPause(Go,new RoutedEventArgs());
            if(ModelsTab.IsChecked!=true)throw new Exception("Navigation");
            Width=MinWidth;Height=MinHeight;
            VisualCheck.Render(this,"models-compact");
            Width=1040;Height=704;
            await Manager.Preview(this);
        }
        finally { Directory.Delete(temp,true); }
        Console.WriteLine("PASS first run / missing models / model navigation / download states");
    }

    private void WarmupCheck()
    {
        generation++;
        state = Phase.Warming;
        warmStarted = Environment.TickCount64 - 23000;
        UpdateUi();
        foreach (var stage in new[]{"engine","cuda","speech","speech_warmup","service","warmup"})
        {
            Handle(new Reply("progress",generation, Device:"cuda",Accelerator:"cuda",Stage:stage));
            if (WarmTitle.Text.Length==0 || !Status.Text.Contains(WarmTitle.Text) || WarmPanel.Visibility!=Visibility.Visible ||
                WarmTime.Text.Length==0 || Go.IsEnabled || !StopButton.IsEnabled || streams.Count!=0)
                throw new Exception("Missing startup state " + stage);
        }
        string last = WarmTitle.Text;
        Handle(new Reply("progress",generation-1,Stage:"service"));
        if (WarmTitle.Text!=last || !last.Contains("GPU") || !WarmTarget.Text.Contains("1.8B"))
            throw new Exception("Stale progress was accepted");
        VisualCheck.Render(this,"warmup");
        Width=MinWidth; Height=MinHeight;
        Handle(new Reply("progress",generation, Quality:2,Accelerator:"hybrid",Stage:"warmup"));
        VisualCheck.Render(this,"warmup-compact");
        if (!WarmTitle.Text.Contains("GPU + CPU") || WarmTitle.ActualWidth>WarmPanel.ActualWidth ||
            WarmTitle.ActualHeight==0) throw new Exception("Small warmup layout");
        Handle(new Reply("progress",generation,Accelerator:"cpu",Stage:"service"));
        if (!WarmTarget.Text.Contains("CPU") || !WarmNote.Text.Contains("改用 CPU")) throw new Exception("CPU fallback");
        warmStarted=Environment.TickCount64-StartupSeconds*1000;
        Handle(new Reply("ready",generation));
        if (state!=Phase.Paused || !warning.Contains("150") || streams.Count!=0 || WarmPanel.Visibility==Visibility.Visible)
            throw new Exception("Late ready accepted");
        End();
        warning="";
        Width=1040; Height=704;
        Console.WriteLine("PASS real progress rendering / stale messages / fallback / total timeout");
    }

    public void Demo()
    {
        if(Mode!=0 || Quality!=0) throw new Exception("Default language or quality");
        HighMode.IsChecked=true;
        if(Quality!=1) throw new Exception("7B");
        CpuOnly.IsChecked=true;
        if(Quality!=0 || HighMode.IsEnabled || HybridMode.IsEnabled) throw new Exception("CPU only");
        CpuOnly.IsChecked=false;
        if(!HighMode.IsEnabled || !HybridMode.IsEnabled) throw new Exception("GPU modes unavailable");
        var demos=new [] {
            new SoundApp(1,0,"Zoom","Project review",true,""),
            new SoundApp(2,0,"Chrome","Demo",false,""),
            new SoundApp(3,0,"Teams","Microsoft Teams",false,""),
            new SoundApp(4,0,"Media Player","音樂播放器",false,""),
            new SoundApp(5,0,"Edge","會議",false,"")
        };
        AppList.Children.Clear();
        tiles.Clear();
        foreach(var a in demos)
        {
            var tile=MakeTile(a,a.Id==1);
            tiles.Add(a.Id,tile);
            AppList.Children.Add(tile.Box);
        }
        UpdateUi();
        VisualCheck.Render(this,"idle");
        WarmupCheck();
        HybridMode.IsChecked=true;
        state=Phase.Listening;
        hardware="辨識 GPU";
        translationMs=847;
        delay=1.6;
        Vram.Text="顯存 5.4 / 6.0 GiB";
        tiles[1].Level.Value=73;
        UpdateUi();
        var r = new Reply("caption", Pid:1,Start:1719973000000,End:1719973003000,Final:true,
            Language:"en",Original:"The meeting starts at three o'clock this afternoon.",Chinese:"會議今天下午三點開始。");
        history.Apply(r,"Zoom");
        history.Apply(r with {Start=r.Start+4000,Original="Can we review the timeline together?",Chinese="我們可以一起看看時程表嗎？"},"Zoom");
        history.Apply(r with {Start=r.Start+8500,Original="We need to finish the project by next Friday.",Chinese="我們必須在下週五之前完成專案。"},"Zoom");
        history.Apply(r with {Start=r.Start+13000,Final=false,Original="I'll send you the details.",Chinese="我會把詳細資訊寄給你。"},"Zoom");
        Display();
        VisualCheck.Render(this,"main");
        Width=MinWidth;
        Height=MinHeight;
        VisualCheck.Render(this,"compact");
        if (AppList.ActualWidth<100 || ProfileOptions.ActualWidth<225 || Metrics.ActualWidth<160)
            throw new Exception("Compact layout");
        Width=1040;
        Height=704;
        int oldGeneration=generation;
        Handle(new Reply("model",generation,Device:"cuda",Quality:0,Accelerator:"cuda",Fallback:"runtime"));
        if (Quality!=0 || generation!=oldGeneration || state!=Phase.Listening ||
            history.Lines.Count!=4 || !warning.Contains("標準") || !ModelHint.Text.Contains("1.8B"))
            throw new Exception("Fallback UI did not preserve the active session");
        Console.WriteLine("PASS fallback UI / caption retention / no duplicate requests");
        warning="";
        UpdateStatus();
        ChineseOnly.IsChecked=true;
        VisualCheck.Render(this,"mono");
        if (WindowBilingual) throw new Exception("Original still visible");
        var sample = new Overlay();
        sample.Update(history.Lines.TakeLast(2).ToList(),"翻譯中",false);
        VisualCheck.Render(sample,"overlay");
        Pause();
        if(history.Lines.Count!=3) throw new Exception("Pause");
        End();
        if(history.Lines.Count!=0) throw new Exception("End");
        Console.WriteLine("PASS controls / layout / pause / end");
    }
}

public static class VisualCheck
{
    [STAThread] public static void Main(string[] args)
    {
        App app = new();
        app.InitializeComponent();
        if(args.Contains("--upgrade"))
        {
            Task.Run(MainWindow.UpgradeCheck).GetAwaiter().GetResult();
            return;
        }
        if(args.Contains("--online"))
        {
            var live=Task.Run(()=>new UpdateClient().Check(Path.GetFullPath("dist/LiveTranslator-1.3.2"),default)).GetAwaiter().GetResult();
            Console.WriteLine($"PASS private signed release {live.Next.Version} / {live.Changes.Length} changes");
            return;
        }
        if(args.Contains("--session"))
        {
            MainWindow shell=new MainWindow(Path.GetFullPath(Environment.GetEnvironmentVariable("LT_TEST_HOME") ?? "dist/LiveTranslator-1.3.2"));
            shell.Loaded += async (_,_)=>{
                try
                {
                    await shell.SessionCheck();
                    Console.WriteLine("PASS WPF session check");
                    app.Shutdown(0);
                }
                catch(Exception error)
                {
                    Console.WriteLine(error);
                    app.Shutdown(1);
                }
            };
            app.MainWindow=shell;
            Environment.ExitCode=app.Run();
            return;
        }
        if(args.Contains("--settings"))
        {
            // Give the test executable the same signed metadata the shipped WPF app sees at startup.
            foreach(string name in new[]{"version.json","version.sig"})
                File.Copy(Path.Combine("dist/LiveTranslator-1.3.2",name),Path.Combine(AppContext.BaseDirectory,name),true);
            new MainWindow().SettingsCheck();
            return;
        }
        MainWindow window=new();
        if(args.Contains("--models"))
        {
            var pump=new DispatcherFrame();
            window.Dispatcher.InvokeAsync(async ()=>{
                try {await window.ModelPageCheck();}
                catch(Exception e) {Console.WriteLine(e); Environment.ExitCode=1;}
                finally {pump.Continue=false;}
            });
            Dispatcher.PushFrame(pump);
            return;
        }
        window.Demo();
    }

    public static void Render(Window window, string label)
    {
        var root=(FrameworkElement)window.Content;
        int w=(int)window.Width,h=(int)window.Height;
        root.Measure(new Size(w,h));
        root.Arrange(new Rect(0,0,w,h));
        root.UpdateLayout();
        var bmp=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        var bg=new DrawingVisual();
        using(var dc=bg.RenderOpen())dc.DrawRectangle(window.Background,null,new Rect(0,0,w,h));
        bmp.Render(bg);
        bmp.Render(root);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var output=File.Create(".tools/"+label+".png");
        encoder.Save(output);
    }
}

public partial class ModelManager
{
    internal Task Preview(Window window)
    {
        rows[ModelCatalog.English].State=rows[ModelCatalog.Standard].State=State.Ready;
        Notify();
        VisualCheck.Render(window,"models");
        if(!Ready)throw new Exception("English pair");
        SetSelection(1,2,false);
        if(Ready || !Missing.Contains("Whisper") || !Missing.Contains("7B"))throw new Exception("Japanese + hybrid pair");
        SetSelection(0,0,false);
        var row=rows[ModelCatalog.Large];
        row.State=State.Paused;row.Partial=row.Spec.Size/3;
        Render();
        VisualCheck.Render(window,"models-resume");
        if(row.Action!="續傳" || !row.CanDiscard)throw new Exception("Resume");
        SetSelection(0,0,true);
        if(rows[ModelCatalog.Standard].CanRemove || SetFolder.IsEnabled)throw new Exception("Model in use");
        return Task.CompletedTask;
    }
}
