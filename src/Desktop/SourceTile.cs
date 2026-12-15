using LiveTranslator.Audio;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Runtime.InteropServices;

namespace LiveTranslator;

public partial class MainWindow
{
    private sealed record Tile(SoundApp App, CheckBox Box, ProgressBar Level)
    {
        public bool Lost { get; set; }
    }

    private Tile MakeTile(SoundApp app,bool selected)
    {
        var layout = new DockPanel();
        var icon = new Border { Width=32, Height=32, CornerRadius=new CornerRadius(8), Margin=new Thickness(0,0,11,0), VerticalAlignment=VerticalAlignment.Center };
        if(Extract(app.IconPath) is { } image) icon.Child=new Image { Source=image,Height=26,Width=26 };
        else
        {
            icon.Background=BrushFrom("#EAF0F5");
            icon.Child=new TextBlock {Text=app.Name[..1].ToUpper(),Foreground=BrushFrom("#426679"),
                HorizontalAlignment=HorizontalAlignment.Center,FontWeight=FontWeights.SemiBold,FontSize=16};
        }
        layout.Children.Add(icon);
        var details=new StackPanel();
        var row=new DockPanel();
        var meter=new ProgressBar { Width=41,Height=4,Maximum=100,
            Background=BrushFrom("#E0E8EA"),Foreground=Accent, BorderThickness=new Thickness(0),
            VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(7,0,0,0) };
        DockPanel.SetDock(meter,Dock.Right);
        row.Children.Add(meter);
        row.Children.Add(new TextBlock {Text=app.Name,FontSize=14,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis});
        details.Children.Add(row);
        string subtitle=app.HasSharedAudio ? "程式音訊 · 包含其他分頁" :
                 string.IsNullOrWhiteSpace(app.Detail) ? "背景播放程式" : app.Detail;
        details.Children.Add(new TextBlock {Text=subtitle,FontSize=11.5,Foreground=(Brush)FindResource("Muted"),
            TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,2,0,0)});
        layout.Children.Add(details);
        var box = new CheckBox {Content=layout, IsChecked=selected,Style=(Style)FindResource("Picker"),
            ToolTip=$"{app.Name}  ·  PID {app.Id}\n{app.Detail}\n同一程序的視窗會一起收音"};
        box.Checked+=SelectChanged;
        box.Unchecked+=SelectChanged;
        System.Windows.Automation.AutomationProperties.SetName(box,app.Name);
        return new Tile(app,box,meter);
    }

    [DllImport("shell32.dll", CharSet=CharSet.Unicode)]
    private static extern uint ExtractIconExW(string path, int index, out nint large, nint small, int count);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint handle);
    private static BitmapSource? Extract(string path)
    {
        if (path.Length<3 || path[1]!=':') return null;
        nint handle=0;
        try
        {
            if (ExtractIconExW(path,0,out handle,0,1)==1 && handle!=0)
            {
                var image=Imaging.CreateBitmapSourceFromHIcon(handle,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or COMException) { }
        finally { if (handle!=0) DestroyIcon(handle); }
        return null;
    }
}
