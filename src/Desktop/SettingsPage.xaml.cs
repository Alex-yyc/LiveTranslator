using LiveTranslator.Updates;
using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LiveTranslator;

public partial class SettingsPage:UserControl
{
    internal static readonly string Current=typeof(SettingsPage).Assembly.GetName().Version!.ToString(3);
    private string home=AppContext.BaseDirectory;
    private UpdatePlan? offer;
    private Release? installed;
    private CancellationTokenSource? operation;
    private bool canInstall;
    internal bool SaveChoices=>Remember.IsChecked==true;
    internal bool SavePositions=>Positions.IsChecked==true;
    internal bool OpenOverlay=>Floating.IsChecked==true;
    internal bool Installing {get;private set;}
    internal bool Working=>operation!=null;
    internal event Action? Changed;
    internal event Action? Restart;
    internal event Action? OverlayChoice;
    internal Func<bool>? Save;
    internal void Cancel()=>operation?.Cancel();

    public SettingsPage()
    {
        InitializeComponent();
        Floating.Click+=(_,_)=>OverlayChoice?.Invoke();
        VersionText.Text="目前版本  v"+Current;
    }

    internal void Initialize(string directory,Preferences p)
    {
        home=directory;
        Remember.IsChecked=p.Remember;
        Positions.IsChecked=p.Positions;
        Floating.IsChecked=p.AutoFloat;
        try
        {
            installed=Release.Open(home);
            if(installed.Version!=Current)throw new InvalidDataException();
            ListModules();
        }
        catch
        {
            installed=null;
            Import.IsEnabled=false;
            Info("找不到有效的版本清單。請重新解壓縮完整版本後再更新。",true);
            Action.IsEnabled=false;
        }
    }

    internal void Availability(bool allowed)
    {
        canInstall=allowed;
        Guard.Visibility=allowed || Installing ? Visibility.Collapsed:Visibility.Visible;
        Guard.Text="請先結束翻譯，並等模型作業完成後再安裝更新。";
        Action.IsEnabled=installed!=null && (operation!=null || offer==null || allowed);
    }

    private void Info(string message,bool error=false)
    {
        Indicator.Text=error?"\uE7BA":"\uE73E";
        Status.Text=message;
        Status.Foreground=Indicator.Foreground=error?Brushes.SaddleBrown:(Brush)FindResource("Teal");
    }

    private static string Format(long n)=>n<1_000_000 ? $"{Math.Ceiling(n/1000d)} KB":ModelSpec.Format(n);
    private void ListModules()
    {
        if(installed==null)return;
        string[] order=["App","Engine","Runtime","Backend","Framework","Updater"];
        Components.ItemsSource=installed.Parts.OrderBy(p=>Array.IndexOf(order,p.Id)).Select(p=>{
            var change=offer?.Changes.SingleOrDefault(c=>c.Id==p.Id);
            return new {p.Title, Version=p.Version+(change==null?"":" → "+change.Version),
                Status=change==null?(offer==null?"已安裝":"無須更新"):Format(change.Size),
                Color=change==null?"#617787":"#00796E"};
        }).ToList();
        Notes.Visibility=Later.Visibility=offer==null?Visibility.Collapsed:Visibility.Visible;
        Notes.Text=offer?.Next.Notes??"";
        Amount.Text=offer==null?"":(offer.Offline==null?"本次下載 ":"本次匯入 ")+Format(offer.Bytes);
        VersionText.Text="目前版本  v"+installed.Version+(offer==null?"":"   →   v"+offer.Next.Version);
    }

    private void Dismiss(object sender,RoutedEventArgs e)
    {
        offer=null;
        Info("已延後更新，可隨時重新檢查。");
        ResetAction();
    }

    private void ResetAction()
    {
        LocalActions.IsEnabled=true;
        Progress.Visibility=Visibility.Collapsed;
        Label.Text=offer==null?"檢查更新":"立即更新";
        ActionIcon.Text=offer==null?"\uE72C":"\uE896";
        ListModules();Availability(canInstall);
    }

    private void Browse(object sender,RoutedEventArgs e)
    {
        try {Process.Start(new ProcessStartInfo("https://github.com/"+Release.Repository+"/releases/latest"){UseShellExecute=true});}
        catch {Info("請在瀏覽器開啟 github.com/"+Release.Repository+"/releases/latest",true);}
    }

    private async void RunAction(object sender,RoutedEventArgs e)
    {
        if(operation!=null){Cancel();return;}
        if(installed==null)return;
        string? path=null;
        if(sender==Import)
        {
            var picker=new Microsoft.Win32.OpenFileDialog { Title="選取 LiveTranslator-Update 更新包", Filter="更新包 (*.zip)|*.zip" };
            if(picker.ShowDialog(Window.GetWindow(this))!=true)return;
            path=picker.FileName;
            offer=null;
        }
        var plan=offer;
        if(plan!=null)
        {
            if(!canInstall)return;
            var answer=MessageBox.Show(Window.GetWindow(this),(plan.Offline==null?"下載":"匯入")+$" {Format(plan.Bytes)} 並安裝 v{plan.Next.Version}？\n完成後會自動重新啟動聽譯。模型和偏好設定將保留。",
                "聽譯 · 程式更新",MessageBoxButton.OKCancel,MessageBoxImage.Question);
            if(answer!=MessageBoxResult.OK || !canInstall)return;
        }
        using var cancel=new CancellationTokenSource();
        operation=cancel;
        LocalActions.IsEnabled=false;
        Installing=plan!=null;
        Changed?.Invoke();
        Label.Text="取消";ActionIcon.Text="\uE711";
        Later.Visibility=Visibility.Collapsed;
        Progress.Visibility=Visibility.Visible;Progress.IsIndeterminate=plan==null;Progress.Value=0;
        var client=new UpdateClient();
        bool restart=false;
        try
        {
            if(plan==null)
            {
                Info(path==null?"正在檢查 GitHub 上的已簽署版本…":"正在驗證本機更新包…");
                var result=await Task.Run(()=>client.Check(home,cancel.Token,path));
                if(result.Local.Version!=installed.Version)throw new InvalidDataException("本機版本已變動，請重新開啟。");
                if(result.Changes.Length==0)Info(path==null?"已是最新版本。":"已安裝相同版本，無須更新。");
                else {offer=result;Info($"發現新版本，有 {result.Changes.Length} 個元件可更新。");}
            }
            else
            {
                Info(plan.Offline==null?"準備下載更新…":"準備匯入本機更新包…");
                var tick=new Progress<(string Text,long Bytes)>(v=>{
                    if(operation!=cancel)return;
                    Progress.Value=v.Bytes*100d/plan.Bytes;
                    Info($"{v.Text}   ·   {Progress.Value:0}%");
                });
                string job=await Task.Run(()=>client.Stage(home,plan,tick,cancel.Token));
                cancel.Token.ThrowIfCancellationRequested();
                if(Save?.Invoke()!=true)throw new IOException("無法儲存設定，請確認資料夾權限。");
                Install.StartRunner(job);
                restart=true;
            }
        }
        catch(OperationCanceledException) {Info(cancel.IsCancellationRequested?"已取消，本機版本未變更。":"連線逾時，請稍後重試。");}
        catch(InvalidDataException ex){Info(ex.Message,true);}
        catch(IOException ex){Info("更新未完成。"+ex.Message,true);}
        catch(Exception){Info("更新未完成，請確認完整解壓縮且資料夾可寫入。",true);}
        finally
        {
            operation=null;Installing=false;
            ResetAction();
            Changed?.Invoke();
        }
        if(restart)Restart?.Invoke();
    }
}
