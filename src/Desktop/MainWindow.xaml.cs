using LiveTranslator.Audio;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace LiveTranslator;

public partial class MainWindow : Window
{
    private enum Phase { Idle, Warming, Listening, Paused }
    private Phase state;
    private int generation;
    private int Mode => Japanese.IsChecked==true ? 1 : Auto.IsChecked==true ? 2 : 0;
    private int Quality => HighMode.IsChecked==true ? 1 : HybridMode.IsChecked==true ? 2 : 0;
    private bool settingProfile;
    private readonly CancellationTokenSource monitoring = new();
    private string accelerator="";
    private int translationMs;
    private readonly History history = new();
    private readonly string home = AppContext.BaseDirectory;
    private EngineClient? engine;
    private readonly Dictionary<int, ProcessCapture> streams = [];
    private readonly Dictionary<int, Tile> tiles = [];
    private readonly Dictionary<int,string> sessionNames = [];
    private readonly DispatcherTimer meter = new() { Interval=TimeSpan.FromMilliseconds(105) };
    private Overlay? overlay;
    private bool autoFloat=true, following=true, refreshing, closing, retry;
    private string warning="", hardware="";
    private long lastWarning, warmStarted;
    private double? delay;
    private const string HomeLabel = "勾選要翻譯的程式，按下開始後可查看音量";
    private static readonly Brush Accent=BrushFrom("#00796E"), Warning=BrushFrom("#AC5410");
    private static Brush BrushFrom(string s)
    {
        var b=(SolidColorBrush)new BrushConverter().ConvertFrom(s)!; b.Freeze(); return b;
    }
    public static readonly DependencyProperty WindowBilingualProperty =
        DependencyProperty.Register(nameof(WindowBilingual),typeof(bool),typeof(MainWindow),new PropertyMetadata(true));
    public bool WindowBilingual { get=>(bool)GetValue(WindowBilingualProperty); set=>SetValue(WindowBilingualProperty,value); }

    public MainWindow()
    {
        InitializeComponent();
        SetBinding(WindowBilingualProperty,new Binding("IsChecked"){ Source=Bilingual });
        English.IsChecked=true;
        StandardMode.IsChecked=true;
        LoadPreferences();
        Settings.Changed+=()=>{
            if(closing)return;
            LiveTab.IsEnabled=ModelsTab.IsEnabled=!Settings.Installing;
            UpdateUi();
        };
        Settings.OverlayChoice+=()=>autoFloat=Settings.OpenOverlay;
        Settings.Save=SavePreferences;
        Settings.Restart+=Close;
        Manager.Changed+=()=>{if(!closing)UpdateUi();};
        Captions.ItemsSource=history.Lines;
        Loaded+=async (_,_)=>{
            ReportUpdate();
            var initialize=Manager.InitializeAsync(home);
            if(ModelCatalog.Required(Mode,Quality).Any(m=>!m.Complete(Manager.Root))) ModelsTab.IsChecked=true;
            _=Task.Run(()=>GpuMemory.Monitor(text=>Dispatcher.InvokeAsync(()=>{
                if (!closing) Vram.Text=text;
            }), monitoring.Token));
            await GetSources();
            if (!closing) meter.Start();
            await initialize;
        };
        meter.Tick+=Tick;
        StateChanged+=(_,_) => SizeButton.Content=WindowState==WindowState.Maximized ? "\uE923" : "\uE922";
        Closing+=async (_,e)=>{
            if(closing) {e.Cancel=Manager.Working || Settings.Working;return;}
            closing=true;
            Settings.Cancel();
            SavePreferences();
            meter.Stop();
            monitoring.Cancel();
            Manager.Shutdown();
            End();
            overlay?.Shutdown();
            if(Manager.Working || Settings.Working)
            {
                // Let canceled transfers flush resumable files and remove temporary imports.
                e.Cancel=true;
                IsEnabled=false;
                do {await Task.Delay(50);} while(Manager.Working || Settings.Working);
                Close();
            }
        };
    }

    private void ReportUpdate()
    {
        var args=Environment.GetCommandLineArgs();
        if(args is [_, "--updated",var job] && Guid.TryParseExact(job,"N",out _))
        {
            var release=Updates.Release.Open(home);
            if (release.Version!=SettingsPage.Current ||
                release.Parts.Any(p=>p.Files.Any(f=>!File.Exists(Path.Combine(home,f)))))return;
            string flag=Updates.Install.Inside(home,"Backup/"+job+"/started");
            using var written=File.Open(flag,FileMode.CreateNew,FileAccess.Write);
        }
    }

    private void Navigate(object sender,RoutedEventArgs e)
    {
        if (LivePage==null) return;
        bool models=sender==ModelsTab;
        bool preferences=sender==SettingsTab;
        LivePage.Visibility=LiveFooter.Visibility=models || preferences?Visibility.Collapsed:Visibility.Visible;
        Manager.Visibility=models?Visibility.Visible:Visibility.Collapsed;
        Settings.Visibility=preferences?Visibility.Visible:Visibility.Collapsed;
        if(models) Manager.SetSelection(Mode,Quality,state!=Phase.Idle);
        else UpdateUi();
    }

    private async void Refresh(object sender,RoutedEventArgs e) => await GetSources();

    private async Task GetSources()
    {
        if (refreshing || state is Phase.Warming or Phase.Listening) return;
        refreshing=true;
        var selected=Selected().Select(t=>(t.App.Id,t.App.Born)).ToHashSet();
        SourceHint.Text="正在取得應用程式清單…";
        Go.IsEnabled=RefreshButton.IsEnabled=false;
        try
        {
            var apps=await Task.Run(Sources.List);
            if (closing) return;
            AppList.Children.Clear();
            tiles.Clear();
            foreach (var app in apps.OrderByDescending(a=>selected.Contains((a.Id,a.Born))))
            {
                var tile = MakeTile(app,selected.Contains((app.Id,app.Born)));
                tiles.Add(app.Id,tile);
                AppList.Children.Add(tile.Box);
            }
            if (tiles.Count==0)
                AppList.Children.Add(new TextBlock { Text="尚未找到來源。請先開啟會議視窗，再按右上角重新整理。",TextWrapping=TextWrapping.Wrap });
        }
        catch { Warn("暫時無法取得程式清單，請重新整理。"); }
        finally {refreshing=false; UpdateUi();}
    }

    private List<Tile> Selected() => tiles.Values.Where(t=>t.Box.IsChecked==true).ToList();

    private void SelectChanged(object sender,RoutedEventArgs e)
    {
        if(!refreshing) UpdateUi();
    }

    private void StartPause(object sender,RoutedEventArgs e)
    {
        if(Settings.Installing)return;
        if (state==Phase.Listening)
        {
            Pause();
            return;
        }
        if (state==Phase.Warming || refreshing) return;
        if (!Manager.Recheck()) {ModelsTab.IsChecked=true;UpdateUi();return;}
        if (Selected().Count==0) return;
        retry=false;
        Start();
    }

    private void Start(long? initialStart=null)
    {
        warning="";
        Manager.SetSelection(Mode,Quality,state!=Phase.Idle);
        if (!Manager.Recheck())
        {
            if(state!=Phase.Idle)Pause(true);
            ModelsTab.IsChecked=true;
            UpdateUi();
            return;
        }
        if(EngineClient.CheckInstallation(home,Mode,Manager.Root,Quality) is { } missing)
        {
            if (state!=Phase.Idle) Pause();
            Warn("缺少 "+missing+"，請補齊離線套件。");
            return;
        }

        generation++;
        int current=generation;
        state=Phase.Warming;
        warmStarted=initialStart ?? Environment.TickCount64;
        if (ExpireWarmup()) return;
        delay=null;
        translationMs=0;
        accelerator=hardware="";
        ShowWarmup(new Reply("progress",current,Stage:engine==null ? "engine" : "configure"));
        UpdateUi();
        if (engine==null)
        {
            engine=new();
            _=Observe(engine,home);
        }
        if (state!=Phase.Warming || current!=generation) return;
        try {engine?.Configure(current,Mode,Quality,Manager.Available(ModelCatalog.Standard));}
        catch (IOException) {Failure("引擎未回應，請按繼續翻譯。");}
    }

    private async Task Observe(EngineClient worker,string home)
    {
        try
        {
            await worker.RunAsync(home,CpuOnly.IsChecked==true, msg =>
                Dispatcher.InvokeAsync(()=> {if (engine==worker && !closing) Handle(msg);}),Manager.Root);
        }
        catch(Exception) { /* Surface a local diagnostic below without logging any speech. */ }
        if (engine!=worker || closing) return;
        if (RetryStandard()) return;
        if(state==Phase.Listening && !retry)
        {
            retry=true;
            Pause(true);
            Start();
            Warn("引擎已中斷，正在重新連線。");
            return;
        }
        Failure("離線引擎已停止。請確認套件完整，或結束後改選「僅用 CPU」。");
    }

    private void SetStandard()
    {
        // Machine-initiated fallback must not start a second reconfiguration.
        settingProfile=true;
        try { StandardMode.IsChecked=true; }
        finally { settingProfile=false; }
    }

    private bool RetryStandard()
    {
        if (ExpireWarmup()) return true;
        if (Quality==0 || !Manager.Available(ModelCatalog.Standard) || state is not (Phase.Listening or Phase.Warming)) return false;
        long? initialStart=state==Phase.Warming ? warmStarted : null;
        Pause(true);
        SetStandard();
        Start(initialStart);
        if (state==Phase.Warming) Warn("7B 未能啟動，正改用標準 1.8B。");
        return true;
    }

    private void ApplyProfile(Reply r)
    {
        if (r.Quality==0 && Quality!=0) SetStandard();
        hardware=r.Device=="cuda" ? "辨識 GPU" : "辨識 CPU";
        accelerator=r.Accelerator;
        string reason=r.Fallback switch
        {
            "missing"=>"缺少 7B 模型，已改用標準 1.8B。",
            "nogpu"=>"GPU 不可用，已改用標準 1.8B（CPU）。",
            "load"=>"7B 載入失敗，已改用標準 1.8B。",
            "runtime"=>"7B 翻譯中斷，已改用標準 1.8B 並重試。",
            "cpu"=>"GPU 翻譯失敗，已改用標準 1.8B（CPU）。",
            _=>r.Device=="cpu" && CpuOnly.IsChecked!=true ? "GPU 不可用，已改用本機 CPU。" : ""
        };
        if (reason!="") Warn(reason);
    }

    private void Handle(Reply r)
    {
        if (ExpireWarmup()) return;
        if(r.Kind=="error")
        {
            if (RetryStandard()) return;
            Failure(r.Error switch {
                "ServiceTimeout"=>"翻譯服務未能在 60 秒內就緒，請釋放資源後重試。",
                "WarmupTimeout"=>"翻譯暖機逾時，請釋放資源後重試。",
                _=>"離線引擎載入或處理失敗（"+r.Error+"），請確認模型檔案。"
            });
            return;
        }
        if (r.Generation!=generation) return;
        if (r.Kind=="progress" && state==Phase.Warming)
        {
            ShowWarmup(r);
            return;
        }
        if (r.Kind=="ready" && state==Phase.Warming)
        {
            ApplyProfile(r);
            state=Phase.Listening;
            foreach (var tile in Selected())
            {
                int id=tile.App.Id, gen=generation, mode=Mode;
                var worker=engine!;
                sessionNames[id]=tile.App.Name;
                var capture=new ProcessCapture(id,tile.App.Born,
                    frame=>worker.Feed(id,gen,mode,frame),
                    error=>Dispatcher.InvokeAsync(()=>SourceFailed(id,gen,error)));
                streams[id]=capture;
                capture.Start();
            }
            UpdateUi();
            if(autoFloat && overlay?.IsVisible!=true) ShowOverlay();
            return;
        }
        if (r.Kind=="model" && state==Phase.Listening)
        {
            ApplyProfile(r);
            UpdateUi();
            return;
        }
        if (r.Kind=="overload")
        {
            Warn("音訊處理落後，已略過較早片段。可減少同時翻譯的來源。");
            return;
        }
        if (state!=Phase.Listening || r.Kind!="caption" || !streams.ContainsKey(r.Pid)) return;
        if(r.Final && r.Chinese.Length!=0)
        {
            delay=Math.Max(0,(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()-r.End)/1000d);
            translationMs=r.TranslationMs;
            UpdateStatus();
        }
        double offset=Scroller.VerticalOffset;
        var first=history.Lines.FirstOrDefault();
        FrameworkElement? container=first==null ? null : Captions.ItemContainerGenerator.ContainerFromItem(first) as FrameworkElement;
        double removedHeight=container?.ActualHeight ?? 0;
        history.Apply(r,sessionNames[r.Pid]);
        retry=false;
        if (!following && first!=null && !history.Lines.Contains(first) && first.Final)
            Scroller.ScrollToVerticalOffset(Math.Max(0,offset-removedHeight));
        Display();
    }

    private void SourceFailed(int pid,int gen,Exception error)
    {
        if (closing || gen!=generation || !streams.Remove(pid,out var capture))return;
        capture.Dispose();
        engine?.Feed(-pid,generation,Mode,null);
        var tile=tiles[pid];
        tile.Level.Value=0;
        tile.Box.IsChecked=false;
        tile.Box.IsEnabled=false;
        tile.Lost=true;
        history.DiscardDrafts(pid);
        if (streams.Count==0) Pause();
        else UpdateUi();
        string why=error is COMException ? $"擷取失敗（{error.HResult:X8}）" : "已關閉或無法擷取";
        Warn($"{tile.App.Name} {why}。"+(streams.Count==0?"請重新整理並選取來源。":"其他來源仍在翻譯。"));
    }

    private void DropStreams()
    {
        generation++;
        foreach(var stream in streams.Values) stream.Dispose();
        streams.Clear();
        foreach(var t in tiles.Values) t.Level.Value=0;
        history.DiscardDrafts();
    }

    private void Pause(bool shutdown=false)
    {
        state=Phase.Paused;
        DropStreams();
        if (!shutdown)
        {
            try { engine?.Configure(generation,-1); }
            catch (IOException) { shutdown=true; }
        }
        if (shutdown) ReleaseEngine();
        UpdateUi();
    }

    private void ReleaseEngine()
    {
        var old=engine;
        engine=null;
        old?.Dispose();
        accelerator=hardware="";
        translationMs=0;
        delay=null;
    }

    private void Failure(string message)
    {
        Pause(true);
        Warn(message);
    }

    private void ChangeLanguage(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (state is Phase.Idle or Phase.Paused) {UpdateUi();return;}
        DropStreams();
        Start();
    }

    private void ChangeProcessor(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        if (CpuOnly.IsChecked==true) SetStandard();
        UpdateUi();
    }

    private void ChangeQuality(object sender, RoutedEventArgs e)
    {
        if (settingProfile || !IsInitialized) return;
        if (state==Phase.Listening)
        {
            DropStreams();
            Start();
            return;
        }
        if (state==Phase.Paused) ReleaseEngine();
        UpdateUi();
    }

    private void UpdateProfilePicker()
    {
        bool cpu=CpuOnly.IsChecked==true;
        ProfileOptions.IsEnabled=state!=Phase.Warming;
        English.IsEnabled=state!=Phase.Warming && Manager.CanChoose(ModelCatalog.English);
        Japanese.IsEnabled=Auto.IsEnabled=state!=Phase.Warming && Manager.CanChoose(ModelCatalog.Multilingual);
        StandardMode.IsEnabled=Manager.CanChoose(ModelCatalog.Standard);
        HighMode.IsEnabled=HybridMode.IsEnabled=!cpu && Manager.CanChoose(ModelCatalog.Large);
        string device=cpu || accelerator=="cpu" ? "CPU" : Quality==2 ? "GPU + CPU" : "GPU";
        ModelHint.Text=$"Hy-MT3 {(Quality==0 ? "1.8B" : "7B")} · {device}";
    }

    private void Stop(object sender, RoutedEventArgs e) => End();

    private void End()
    {
        state=Phase.Idle;
        DropStreams();
        ReleaseEngine();
        sessionNames.Clear();
        history.Lines.Clear();
        delay=null;
        warning="";
        following=true;
        overlay?.SetLocked(false);
        overlay?.Hide();
        if(!closing) UpdateUi();
        else overlay?.Update([],"待命中",false);
    }

    private string StateName => state switch
    {
        Phase.Warming=>warmSummary,
        Phase.Listening=>"翻譯中",
        Phase.Paused=>"已暫停",
        _=>"待命中"
    };

    private void UpdateUi()
    {
        var selected=Selected();
        bool busy=state is Phase.Warming or Phase.Listening;
        WarmPanel.Visibility=state==Phase.Warming?Visibility.Visible:Visibility.Collapsed;
        Manager.SetSelection(Mode,Quality,state!=Phase.Idle);
        bool need=!busy && !Manager.Ready;
        Settings.Availability(state==Phase.Idle && !Manager.Working && !Manager.Scanning);
        Go.IsEnabled=state!=Phase.Warming && !refreshing && (need || selected.Count>0);
        RefreshButton.IsEnabled=!busy && !refreshing;
        CpuOnly.IsEnabled=state==Phase.Idle;
        UpdateProfilePicker();
        StopButton.Visibility=state==Phase.Idle?Visibility.Collapsed:Visibility.Visible;
        CountLabel.Text=selected.Count==0 ? "" : $"已選 {selected.Count} 個";
        foreach(var tile in tiles.Values)
        {
            tile.Box.IsEnabled=!busy && !tile.Lost;
            tile.Box.Opacity=tile.Lost ? .45 : 1;
            tile.Box.Visibility=busy && tile.Box.IsChecked!=true ? Visibility.Collapsed : Visibility.Visible;
        }
        SourceHint.Text=busy?"暫停後可更換來源，收音不含麥克風":HomeLabel;
        GoText.Text=need?"前往模型管理":state switch { Phase.Warming=>"載入中…", Phase.Listening=>"暫停翻譯", Phase.Paused=>"繼續翻譯", _=>"開始翻譯" };
        GoSymbol.Data=Geometry.Parse(state==Phase.Listening?"M 0,0 H 3 V 12 H 0 Z M 8,0 H 11 V 12 H 8 Z":"M 0,0 L 11,7 0,14 Z");
        EmptyHeading.Text=state switch {Phase.Listening=>"正在聆聽", Phase.Warming=>"準備離線模型",Phase.Paused=>"翻譯已暫停",_=>"準備好聽譯了"};
        EmptyHelp.Text=state switch {
            Phase.Listening=>"收到語音後，這裡會顯示翻譯結果。",
            Phase.Warming=>"就緒後會自動開始收音。",
            Phase.Paused=>"確認音訊來源後，按「繼續翻譯」。",
            _=>selected.Count==0?"在左側勾選音訊來源，再按「開始翻譯」。":"已選擇來源。按「開始翻譯」即可聆聽。"
        };
        if(need)
        {
            EmptyHeading.Text="模型尚未就緒";
            EmptyHelp.Text=Manager.Missing+"　請到「模型管理」查看進度、下載或匯入。";
        }
        UpdateStatus();
        Display();
    }

    private void Display()
    {
        int count=history.Lines.Count;
        Empty.Visibility=count==0?Visibility.Visible:Visibility.Collapsed;
        HistoryCount.Text=$"{count} / {History.Capacity}";
        if (following) Scroller.ScrollToEnd();
        Latest.Visibility=following?Visibility.Collapsed:Visibility.Visible;
        if (overlay!=null)
            overlay.Update(history.Lines.TakeLast(2).ToList(),StateName,streams.Count>1);
        SetFloatLabel();
    }

    private void Tick(object? sender,EventArgs e)
    {
        if (ExpireWarmup()) return;
        if (state==Phase.Warming) UpdateWarmClock();
        foreach(var pair in streams)
        {
            var meter=tiles[pair.Key].Level;
            double peak=Math.Max(0,100+Math.Log10(Math.Max(0.00001,pair.Value.TakePeak()))*23);
            meter.Value=Math.Max(peak, meter.Value*0.60);
        }
        if(engine?.HadDrops==true) Warn("引擎忙碌，部分音訊未處理。");
        if(state==Phase.Listening && Environment.TickCount64-lastWarning>15000)warning="";
        UpdateStatus();
    }

    private void Warn(string text)
    {
        warning=text;
        lastWarning=Environment.TickCount64;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        Status.Text=warning.Length==0 || state==Phase.Warming ? StateName : warning;
        Status.ToolTip=Status.Text;
        Status.Foreground=warning.Length==0 || state==Phase.Warming ? (Brush)FindResource("Muted") : Warning;
        StatusDot.Fill=warning.Length!=0 ? Warning : state==Phase.Listening ? Accent : Brushes.LightSlateGray;
        Metrics.Text=hardware+(delay.HasValue ? $"   ·   翻譯 {translationMs} ms   ·   末句延遲 {delay.Value:0.0} 秒" : "");
    }

    private void ScrollChanged(object sender,ScrollChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if(e.ExtentHeightChange==0 && e.VerticalChange!=0)
            following=Scroller.ScrollableHeight-Scroller.VerticalOffset<8;
        if(Scroller.ScrollableHeight<5) following=true;
        Latest.Visibility=following?Visibility.Collapsed:Visibility.Visible;
    }
    private void BackToLatest(object s,RoutedEventArgs e)
    {
        following=true;
        Latest.Visibility=Visibility.Collapsed;
        Scroller.ScrollToEnd();
    }
    private void SetFloatLabel() => FloatLabel.Text=overlay?.Locked==true?"解除穿透":overlay?.IsVisible==true?"收起字幕":"懸浮字幕";
    private void ShowOverlay()
    {
        if(overlay==null)
        {
            overlay=new Overlay();
            overlay.LoadPreferences(defaults);
            overlay.Back+=HideOverlay;
            overlay.LockChanged+=SetFloatLabel;
        }
        autoFloat=true;
        overlay.Show();
        Display();
    }
    private void HideOverlay()
    {
        autoFloat=false;
        overlay?.SetLocked(false);
        overlay?.Hide();
        if (WindowState==WindowState.Minimized) WindowState=WindowState.Normal;
        if(!Settings.Installing)LiveTab.IsChecked=true;
        Activate();
        SetFloatLabel();
    }
    private void ToggleOverlay(object sender, RoutedEventArgs e)
    {
        if(overlay?.Locked==true) overlay.SetLocked(false);
        else if(overlay?.IsVisible==true)HideOverlay();
        else ShowOverlay();
    }
    private void ResizeMain(object s,RoutedEventArgs e) => WindowState=WindowState==WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Minimize(object s,RoutedEventArgs e) => WindowState=WindowState.Minimized;
    private void CloseApp(object s,RoutedEventArgs e)=>Close();
}
