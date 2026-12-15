using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace LiveTranslator;

public partial class Overlay : Window
{
    private const int Shortcut = 0x12C1;
    private bool registered;
    private bool bilingual = true;
    private int size = 24;
    private nint hwnd;
    private IReadOnlyList<Line> latest = [];
    private bool several;
    private string state = "待命中";
    public bool Locked { get; private set; }
    public event Action? Back;
    public event Action? LockChanged;

    public Overlay()
    {
        InitializeComponent();
        var screen = SystemParameters.WorkArea;
        Width = Math.Min(Width,screen.Width-30);
        Left = screen.Left + (screen.Width-Width)/2;
        Top = Math.Max(screen.Top,screen.Bottom-Height-45);
        Closing += (_, e) => {
            if (shutdown) return;
            e.Cancel = true;
            Back?.Invoke();
        };
        Closed += (_,_)=> { if (registered) UnregisterHotKey(hwnd,Shortcut); };
    }

    private bool shutdown;
    public void Shutdown()
    {
        shutdown=true;
        Close();
    }

    private void Created(object? s, EventArgs e)
    {
        hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(HandleKey);
    }

    private nint HandleKey(nint window,int message,nint w,nint l,ref bool handled)
    {
        if (message==0x312 && w==Shortcut)
        {
            handled=true;
            SetLocked(false);
        }
        return 0;
    }

    public void SetLocked(bool value)
    {
        if (Locked==value || hwnd==0) return;
        if(value)
        {
            registered=RegisterHotKey(hwnd,Shortcut,0x4003,0x4C);
            if (!registered)
            {
                Activity.Text="快捷鍵已被占用，未穿透";
                return;
            }
        }
        else if (registered)
        {
            UnregisterHotKey(hwnd,Shortcut);
            registered=false;
        }
        Locked=value;
        int style=GetWindowLongW(hwnd,-20);
        SetWindowLongW(hwnd,-20,value ? style | 0x20 : style & ~0x20);
        Controls.Visibility=value ? Visibility.Collapsed : Visibility.Visible;
        UnlockHint.Visibility=value ? Visibility.Visible : Visibility.Collapsed;
        LockChanged?.Invoke();
    }

    internal void Update(IReadOnlyList<Line> items, string status, bool multiple)
    {
        latest=items;
        state=status;
        several=multiple;
        Paint();
    }

    private void Paint()
    {
        ContentArea.Children.Clear();
        Activity.Text=state;
        if (latest.Count==0)
        {
            Add("聽譯",14,0.72,false);
            Add(state switch {
                "待命中" => "開始翻譯後，字幕會顯示在這裡。",
                "翻譯中" => "正在聆聽，等待發言…",
                _ => state },size,1,true);
            return;
        }
        foreach(var line in latest)
        {
            var opacity = line.Final ? 1d : .70;
            if (several) Add(line.Source,12,.80,false);
            if (bilingual) Add(line.Original,Math.Max(14,size*.74),.85*opacity,false);
            Add(line.Chinese,size,opacity,true);
        }
        Rows.ScrollToEnd();
    }

    private void Add(string text,double font,double opacity,bool translated)
    {
        ContentArea.Children.Add(new TextBlock
        {
            Text=text,FontSize=font,TextWrapping=TextWrapping.Wrap,
            FontWeight=translated ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground=Brushes.White,Opacity=opacity,
            Margin=translated ? new Thickness(0,1,0,10) : new Thickness(0,1,0,2),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
                { Color=Colors.Black,Direction=270,ShadowDepth=1,BlurRadius=3,Opacity=.80 }
        });
    }
    private void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton==MouseButtonState.Pressed && !Locked) DragMove();
    }
    private void ToggleLock(object s,RoutedEventArgs e) => SetLocked(!Locked);
    private void Return(object s,RoutedEventArgs e) => Back?.Invoke();
    private void Smaller(object s,RoutedEventArgs e) {size=Math.Max(16,size-2);Paint();}
    private void Larger(object s,RoutedEventArgs e) {size=Math.Min(48,size+2);Paint();}
    private void ChangeDisplay(object s,RoutedEventArgs e)
    {
        bilingual=!bilingual;
        LanguageToggle.Content=bilingual?"雙語":"繁中";
        Paint();
    }
    private void ChangeAlpha(object s,RoutedPropertyChangedEventArgs<double> e)
    {
        if (Panel!=null) Panel.Background=new SolidColorBrush(Color.FromArgb((byte)(255*e.NewValue/100),16,34,46));
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint window,int id,uint modifier,uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint window,int id);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint window,int n);
    [DllImport("user32.dll")] private static extern int SetWindowLongW(nint window,int n,int value);
}
