using Microsoft.Win32;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;

namespace LiveTranslator;

public partial class ModelManager : UserControl
{
    private enum State { Missing, Paused, Ready, Invalid, Checking, Downloading, Importing }

    private sealed class Row(ModelManager owner, ModelSpec spec) : INotifyPropertyChanged
    {
        public ModelSpec Spec => spec;
        public State State;
        public long Partial;
        public bool Expanded { get; set; }
        public bool Discard;
        public string Error { get; set; }="";
        public Transfer? Progress;
        public CancellationTokenSource? Job;
        public bool Active => Job!=null;
        public bool Ready => State==State.Ready;
        public bool Locked => owner.running && owner.used.Contains(spec);
        public bool Primary => State is State.Missing or State.Paused;
        public bool CanAct => !owner.exclusive && (Primary ? owner.writable : State is State.Ready or State.Invalid or State.Downloading);
        public bool CanVerify => !owner.exclusive && !owner.running && !Active;
        public bool CanRemove => CanVerify && owner.writable;
        public bool CanDiscard => State is State.Downloading or State.Paused && owner.writable && !owner.exclusive;
        public string Name => spec.Name;
        public string Usage => spec.Usage;
        public string Size => ModelSpec.Format(spec.Size);
        public string Location => spec.Location(owner.store.Root);
        public string Source => "Hugging Face · " + spec.Repo + " · " + spec.Revision[..8];
        public string Note => owner.running ? "請先結束翻譯，再驗證或移除模型。" :
            Ready ? "SHA-256 驗證通過" : "移除前請先備份需要保留的檔案。";
        public string Status => State switch {
            State.Ready=>Locked?"使用中":"已安裝", State.Invalid=>"檔案異常", State.Downloading=>"下載中",
            State.Importing=>"匯入中", State.Checking=>"驗證中", State.Paused=>"已暫停", _=>"未安裝" };
        public string Action => State switch {
            State.Downloading=>"暫停", State.Paused=>"續傳", State.Missing=>"下載",
            State.Checking or State.Importing=>"處理中", _=>"管理" };
        public string ActionName => Action+" "+Name;
        public string Tip => Primary ? "從 Hugging Face 取得 "+Name : Active ? Status : "查看模型來源、驗證與移除";
        public string Color => State switch { State.Invalid or State.Paused=>"#A54A16", State.Missing=>"#607382", _=>"#00796E" };
        public string Glyph => State switch { State.Ready=>"\uE930", State.Invalid=>"\uE7BA", State.Missing=>"\uE753",
            State.Paused=>"\uE769", _=>"\uE895" };
        public string ButtonGlyph => State switch { State.Missing=>"\uE896", State.Downloading=>"\uE769",
            State.Paused=>"\uE768", State.Checking or State.Importing=>"\uE895", _=>Expanded?"\uE70E":"\uE70D" };
        public bool HasError => Error!="";
        public bool ShowProgress => Active || State==State.Paused;
        private long Done => Progress?.Done ?? Partial;
        public double Percent => Math.Clamp(100d*Done/spec.Size,0,100);
        public string Details => $"{(State==State.Downloading ? "Hugging Face" : State==State.Checking ? "SHA-256" : Status)}   ·   {Percent:0.#}%     {ModelSpec.Format(Done)} / {Size}";
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Refresh() => PropertyChanged?.Invoke(this,new(null));
    }

    private readonly Dictionary<ModelSpec,Row> rows;
    private readonly CancellationTokenSource lifetime=new();
    private readonly List<CheckBox> choices=[];
    private ModelStore store=new(ModelStore.Default(AppContext.BaseDirectory));
    private string home=AppContext.BaseDirectory;
    private bool running,writable,exclusive,initialized;
    private int mode,quality;
    private ModelSpec[] used=[];
    public event Action? Changed;
    internal string Root => store.Root;
    internal bool Available(ModelSpec m) => rows[m].Ready;
    internal bool Ready => !initialized || (!exclusive && Required.All(r=>r.Ready));
    internal bool CanChoose(ModelSpec m) => !initialized || !running || Available(m);
    private Row[] Required => ModelCatalog.Required(mode,quality).Select(m=>rows[m]).ToArray();
    private bool Busy => rows.Values.Any(r=>r.Active);
    private static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private Window Owner => Window.GetWindow(this);
    internal string Missing => string.Join("、",Required.Where(r=>!r.Ready).Select(r=>r.Name));
    internal bool Scanning { get; private set; }

    public ModelManager()
    {
        InitializeComponent();
        rows=ModelCatalog.All.ToDictionary(m=>m,m=>new Row(this,m));
        Groups.ItemsSource=new[] {
            new { Title="語音辨識", Icon="\uE720", Rows=rows.Values.Take(2).ToArray() },
            new { Title="文字翻譯", Icon="\uE8C1", Rows=rows.Values.Skip(2).ToArray() }
        };
    }

    internal void SetSelection(int language,int profile,bool active)
    {
        bool changed=mode!=language || quality!=profile || active!=running;
        mode=language;quality=profile;running=active;
        used=active ? ModelCatalog.Required(language,profile) : [];
        if(changed && initialized) Render();
    }

    internal async Task InitializeAsync(string directory)
    {
        home=directory;
        store=ModelStore.Open(home);
        initialized=true;
        await Scan();
    }

    internal bool Working => Busy || exclusive;
    internal void Shutdown() => lifetime.Cancel();

    private async Task Scan()
    {
        if (Busy || Scanning || running) return;
        Scanning=true;
        exclusive=true;
        Heading.Text="正在掃描模型資料夾…";Message.Text=Root;
        CloseImport();
        foreach(var row in rows.Values)
        {
            row.State=State.Missing;
            row.Expanded=false;row.Partial=0;row.Error="";
        }
        Notify();
        try
        {
            writable=await Task.Run(store.Writable);
            if(lifetime.IsCancellationRequested)return;
            foreach(var row in rows.Values)
            {
                ReadState(row);
                if(row.State==State.Invalid && row.Spec.Complete(Root)){row.State=State.Checking;row.Error="";}
            }
            exclusive=false;
            Notify();
            // Verify the default English pair first so the optional 7B never blocks it.
            foreach(var spec in new[]{ModelCatalog.English,ModelCatalog.Standard,ModelCatalog.Multilingual,ModelCatalog.Large})
            {
                if(lifetime.IsCancellationRequested)return;
                if(rows[spec].State==State.Checking)await Run(rows[spec],State.Checking);
            }
        }
        finally { Scanning=false;exclusive=false;Notify(); }
    }

    private void ReadState(Row row)
    {
        row.Partial=store.Partial(row.Spec);
        row.State=row.Spec.Present(Root) ? State.Invalid : row.Partial>0 ? State.Paused : State.Missing;
        if(row.State==State.Invalid && row.Error=="")row.Error="檔案不完整或版本不符，請驗證檔案。";
    }

    internal bool Recheck()
    {
        foreach(var r in Required.Where(r=>r.Ready && !r.Spec.Complete(Root)))
        {
            r.Error="找不到完整模型，請重新掃描。";
            ReadState(r);
        }
        Render();
        return Ready;
    }

    private static string Describe(Exception e) => e switch {
        UnauthorizedAccessException=>"沒有檔案存取權限，請確認模型資料夾可讀寫。",
        HttpRequestException h when h.StatusCode!=null=>$"下載失敗（HTTP {(int)h.StatusCode}），請稍後重試或從本機匯入。",
        HttpRequestException or OperationCanceledException=>"網路連線中斷或逾時，請檢查連線後再試。",
        InvalidDataException or IOException=>e.Message,
        _=>"無法處理模型，請確認檔案及資料夾。"
    };
    private void Alert(string text) => MessageBox.Show(Owner,text,"聽譯 · 模型管理",MessageBoxButton.OK,MessageBoxImage.Warning);
    private bool Confirm(string text) => MessageBox.Show(Owner,text,"聽譯 · 模型管理",
        MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;

    private async Task Run(Row row,State action,string? source=null)
    {
        if(row.Active || exclusive || lifetime.IsCancellationRequested)return;
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        row.Job=cancel;
        row.State=action;row.Discard=false;row.Error="";
        row.Progress=new Transfer("",action==State.Downloading ? row.Partial : 0,row.Spec.Size);
        if(action!=State.Checking)row.Expanded=false;
        var progress=new Progress<Transfer>(p=>{
            if(row.Job!=cancel || lifetime.IsCancellationRequested)return;
            if(p.Stage=="驗證中")row.State=State.Checking;
            row.Progress=p;
            row.Refresh();
        });
        Notify();
        try
        {
            if(action==State.Checking) await Task.Run(()=>store.Verify(row.Spec,progress,cancel.Token));
            else await Task.Run(()=>store.Install(row.Spec,source,progress,cancel.Token));
            row.State=State.Ready;
            row.Partial=0;
        }
        catch(Exception e)
        {
            if(!cancel.IsCancellationRequested)row.Error=Describe(e);
            if(row.Discard)
            {
                try { store.Discard(row.Spec); }
                catch(Exception error) { row.Error=Describe(error); }
            }
            ReadState(row);
        }
        finally
        {
            row.Job=null;row.Progress=null;
            Notify();
        }
    }

    private void Notify()
    {
        if(lifetime.IsCancellationRequested)return;
        Render();
        Changed?.Invoke();
    }

    private void Render()
    {
        bool normal=ModelStore.Same(Root,ModelStore.Default(home));
        Location.Text=normal ? @".\Models" : Root;
        Location.ToolTip=Root;
        DefaultLabel.Visibility=Show(normal);
        ResetFolder.Visibility=Show(!normal);
        FolderInfo.Text=normal?"與 LiveTranslator.exe 放在一起，搬移整個程式資料夾就能帶走模型。":"自訂模型資料夾，原位置的檔案會保留。";
        SetFolder.IsEnabled=ResetFolder.IsEnabled=Rescan.IsEnabled=!running && !Busy && !Scanning && !exclusive;
        ImportButton.IsEnabled=writable && !exclusive;
        var installed=rows.Values.Where(r=>r.Ready).ToArray();
        Count.Text=$"已安裝 {installed.Length} / {rows.Count}";
        Storage.Text="模型占用 "+ModelSpec.Format(installed.Sum(r=>r.Spec.Size));
        string label=(mode==0?"英文":mode==1?"日文":"自動")+" · "+(quality==0?"標準":quality==1?"高品質":"省顯存")+"模式";
        var need=Required.Where(r=>!r.Ready).ToArray();
        var fetch=need.Where(r=>r.Primary).ToArray();
        Notice.Visibility=Show(exclusive || !writable || need.Length!=0);
        Bundle.Visibility=Show(!exclusive && writable && fetch.Length!=0);
        Bundle.Content=(fetch.Any(r=>r.Partial>0)?"下載或續傳":"下載所需模型")+" · "+ModelSpec.Format(fetch.Sum(r=>r.Spec.Size-r.Partial));
        if(!exclusive)
        {
            Heading.Text=!writable?"目前的模型資料夾無法寫入":need.Length==0?"":label+" 還有 "+need.Length+" 個模型未就緒";
            Message.Text=!writable?"可使用已驗證的模型。要下載或匯入，請先變更位置。":
                string.Join("　",need.Select(r=>r.Name+"（"+r.Status+"）"));
        }
        string status=running?"翻譯工作階段中":Ready?"已就緒":"模型尚未就緒";
        int tasks=rows.Values.Count(r=>r.Active);
        Summary.Text=label+"　"+status+(tasks>0?$"　·　{tasks} 項檔案作業":"");
        Lamp.Fill=(System.Windows.Media.Brush)FindResource(Ready?"Teal":"Muted");
        foreach(var row in rows.Values)row.Refresh();
    }

    private async void Act(object sender,RoutedEventArgs e)
    {
        var row=(Row)((Button)sender).DataContext;
        if(!row.CanAct)return;
        if(row.State==State.Downloading) row.Job?.Cancel();
        else if(row.Primary) await Run(row,State.Downloading);
        else {row.Expanded=!row.Expanded;row.Refresh();}
    }

    private async void DownloadNeeded(object sender,RoutedEventArgs e)
    {
        if(!writable || exclusive)return;
        await Task.WhenAll(Required.Where(r=>r.Primary).Select(r=>Run(r,State.Downloading)).ToArray());
    }

    private void CancelDownload(object sender,RoutedEventArgs e)
    {
        var row=(Row)((Button)sender).DataContext;
        if(!row.CanDiscard || !Confirm($"取消下載 {row.Name} 並清除已下載的暫存檔？"))return;
        if(row.State==State.Downloading){row.Discard=true;row.Job?.Cancel();}
        else if(row.State==State.Paused)
        {
            try {store.Discard(row.Spec);row.Error="";ReadState(row);}
            catch(Exception ex){row.Error=Describe(ex);}
            Notify();
        }
    }

    private async void Verify(object sender,RoutedEventArgs e)
    {
        var row=(Row)((Button)sender).DataContext;
        if(row.CanVerify)await Run(row,State.Checking);
    }

    private void Remove(object sender,RoutedEventArgs e)
    {
        var row=(Row)((Button)sender).DataContext;
        if(!row.CanRemove || !Confirm($"確定從磁碟移除 {row.Name}？\n\n{row.Location}\n\n只刪除清單中的模型檔案。再次使用前需要重新下載或匯入。"))return;
        try {store.Remove(row.Spec);row.Expanded=false;row.Error="";}
        catch(Exception ex){row.Error=Describe(ex);}
        ReadState(row);Notify();
    }

    private async void Refresh(object sender,RoutedEventArgs e) => await Scan();

    private void CloseImport()
    {
        ImportPane.Visibility=Visibility.Collapsed;
        Choices.Children.Clear();choices.Clear();
        ApplyImport.IsEnabled=false;
    }

    private void ToggleImport(object sender,RoutedEventArgs e)
    {
        if(ImportPane.Visibility==Visibility.Visible){CloseImport();return;}
        Scroll.ScrollToTop();
        ImportPane.Visibility=Visibility.Visible;
        ImportInfo.Text="將複製到目前的模型資料夾，保留原始檔案。";
    }

    private async void Pick(object sender,RoutedEventArgs e)
    {
        string path;
        if(sender==PickFile)
        {
            var picker=new OpenFileDialog { Title="匯入支援的 GGUF 翻譯模型", Filter="GGUF 翻譯模型|*.gguf" };
            if(picker.ShowDialog(Owner)!=true)return;
            path=picker.FileName;
        }
        else
        {
            var picker=new OpenFolderDialog { Title="選擇 Models 資料夾或 Whisper 模型資料夾" };
            if(picker.ShowDialog(Owner)!=true)return;
            path=picker.FolderName;
        }
        Choices.Children.Clear();choices.Clear();
        PickFolder.IsEnabled=PickFile.IsEnabled=ApplyImport.IsEnabled=false;
        ImportInfo.Text="正在搜尋支援的模型…";
        try
        {
            var items=await Task.Run(()=>ModelStore.Scan(path,lifetime.Token));
            if(lifetime.IsCancellationRequested || ImportPane.Visibility!=Visibility.Visible)return;
            foreach(var item in items)
            {
                Row? row=item.Model==null?null:rows[item.Model];
                bool allow=row is {State:State.Missing} && item.Problem=="";
                string name=row?.Name ?? Path.GetFileName(item.Path);
                string reason=item.Problem!=""?item.Problem:allow?"可匯入，複製後驗證":row?.Status+"，略過";
                var check=new CheckBox {Content=$"{name}　{row?.Size}　·　{reason}",IsEnabled=allow,IsChecked=allow,
                    ToolTip=item.Path,Tag=item,Margin=new Thickness(2,4,0,4)};
                check.Checked+=SelectImport;check.Unchecked+=SelectImport;
                Choices.Children.Add(check);choices.Add(check);
            }
            SelectImport(this,new RoutedEventArgs());
        }
        catch(Exception ex){ImportInfo.Text=Describe(ex);}
        finally { PickFolder.IsEnabled=PickFile.IsEnabled=true; }
    }

    private ImportItem[] SelectedImports() => choices.Where(c=>c.IsChecked==true).Select(c=>(ImportItem)c.Tag).ToArray();

    private void SelectImport(object sender,RoutedEventArgs e)
    {
        var picked=SelectedImports();
        ApplyImport.IsEnabled=picked.Length>0;
        ApplyImport.Content=picked.Length==0?"匯入":$"匯入 {picked.Length} 個模型 · {ModelSpec.Format(picked.Sum(i=>i.Model!.Size))}";
        ImportInfo.Text=choices.Count==0?"未找到支援的模型，請確認 GGUF 或 Whisper 資料夾。":"原始檔案會保留，已安裝或下載中的項目會略過。";
    }

    private async void Import(object sender,RoutedEventArgs e)
    {
        var items=SelectedImports();
        CloseImport();
        foreach(var item in items)
        {
            if(lifetime.IsCancellationRequested)return;
            var row=rows[item.Model!];
            if(row.State==State.Missing) await Run(row,State.Importing,item.Path);
        }
    }

    private async void ChangeRoot(object sender,RoutedEventArgs e)
    {
        if(running || Busy || Scanning || exclusive)return;
        string path=ModelStore.Default(home);
        if(sender==SetFolder)
        {
            var picker=new OpenFolderDialog { Title="選取新的模型資料夾",InitialDirectory=Directory.Exists(Root)?Root:home };
            if(picker.ShowDialog(Owner)!=true)return;
            path=picker.FolderName;
        }
        if(ModelStore.Same(path,Root))return;
        var installed=rows.Values.Where(r=>r.Ready).Select(r=>r.Spec).ToList();
        if(!Confirm($"將模型儲存位置改為以下資料夾？\n\n{path}\n\n會複製已安裝的模型並保留原檔。已有的檔案只會驗證，不會覆寫。未完成的下載會留在原位置。"))return;
        CloseImport();
        exclusive=true;
        Heading.Text="正在檢查新位置…";Message.Text=path;Notify();
        var dest=new ModelStore(path);
        try
        {
            if(!await Task.Run(dest.Writable))throw new IOException("選定的資料夾無法寫入。");
            foreach(var model in installed)
            {
                lifetime.Token.ThrowIfCancellationRequested();
                var info=new Progress<Transfer>(t=>{
                    if(exclusive)Heading.Text=$"{model.Name} · {t.Stage} {100d*t.Done/t.Total:0}%";
                });
                if(model.Present(path))await Task.Run(()=>dest.Verify(model,info,lifetime.Token));
                else await Task.Run(()=>dest.Install(model,model.Location(Root),info,lifetime.Token));
            }
            lifetime.Token.ThrowIfCancellationRequested();
            dest.SaveLocation(home);
            store=dest;
        }
        catch(Exception ex)
        {
            if(!lifetime.IsCancellationRequested)Alert(Describe(ex)+"\n仍使用原有位置。");
            return;
        }
        finally {exclusive=false;Notify();}
        await Scan();
    }
}
