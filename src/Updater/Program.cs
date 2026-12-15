using System.Diagnostics;
using System.Runtime.InteropServices;
using LiveTranslator.Updates;

if(args.Length!=1 || !int.TryParse(args[0],out int pid))return 2;
var runner=new DirectoryInfo(AppContext.BaseDirectory);
var job=runner.Parent;
if(runner.Name!="runner" || job?.Parent?.Name!="Backup" || job.Parent.Parent==null ||
    !Guid.TryParseExact(job.Name,"N",out _))return 2;
string home=job.Parent.Parent.FullName;
string app=Path.Combine(home,"LiveTranslator.exe");
string success=Install.Inside(job.FullName,"started");
Process Start(params string[] options)
{
    var info=new ProcessStartInfo(app){WorkingDirectory=home,UseShellExecute=false};
    foreach(var opt in options)info.ArgumentList.Add(opt);
    return Process.Start(info) ?? throw new IOException("無法啟動聽譯。");
}

bool HealthCheck()
{
    if(File.Exists(success))throw new IOException("重複的安裝作業。");
    using var child=Start("--updated",job.Name);
    var timer=Stopwatch.StartNew();
    while(timer.Elapsed<TimeSpan.FromSeconds(75))
    {
        if(child.WaitForExit(200))return false;
        if(File.Exists(success))return !child.WaitForExit(900);
    }
    if(!child.HasExited) {child.Kill(true);child.WaitForExit(10000);}
    return false;
}
try
{
    try
    {
        using var parent=Process.GetProcessById(pid);
        if(!parent.WaitForExit(45000))throw new TimeoutException();
    }
    catch(ArgumentException) { } // The desktop process has already stopped.
    using var guard=new FileStream(Install.Inside(home,"Backup/installation.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
    try
    {
        Install.Apply(home,job.FullName,HealthCheck);
        return 0;
    }
    catch(AggregateException)
    {
        Tell("部分檔案無法還原。請保留 Models 和 Settings，從備份復原或重新解壓縮完整版本。\n"+job.FullName);
    }
    catch(Exception ex)
    {
        using var old=Start("--reverted");
        Tell("更新未完成，已保留或還原原本版本。\n"+ex.Message);
    }
}
catch(Exception ex) {Tell("無法完成更新，請確認程式已關閉且資料夾可寫入。\n"+ex.Message);}
return 1;

static void Tell(string message) => MessageBoxW(0,message,"聽譯 · 更新程式",0x30);
[DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
static extern int MessageBoxW(nint owner,string text,string caption,uint flags);
