using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using LiveTranslator;
using LiveTranslator.Audio;

var home = Path.GetFullPath("dist/LiveTranslator-1.3.2");
if (args is ["--import-check",var from,var to])
{
    await ModelChecks.Import(from,to);
    return;
}
if (args.Contains("--source-check"))
{
    await ModelChecks.Sources();
    return;
}
if (args.Contains("--catalog"))
{
    await ModelChecks.Run();
    return;
}
if (args.Contains("--history"))
{
    var h = new History();
    var draft = new Reply("caption",Pid:17,Start:100,Chinese:"暫定");
    h.Apply(draft,"A");
    h.Apply(draft with { Pid=16,Chinese="另一個來源" },"B");
    h.Apply(draft with { Final=true,Chinese="定稿" },"A");
    h.Apply(draft,"A");
    if (h.Lines.Count!=2 || h.Lines[0].Pid!=16 || h.Lines[1].Chinese!="定稿")
        throw new Exception("Unexpected duplicate or incorrect replacement");
    h.DiscardDrafts();
    if(h.Lines.Count!=1)throw new Exception("Pause cleanup");
    for(int t=250;t>120;t--)
        h.Apply(draft with { Start=t, Final=true },"C");
    if (h.Lines.Count!=100 || h.Lines[0].Start!=151 || h.Lines[^1].Start!=250)
        throw new Exception("Unbounded or unordered subtitles");
    Console.WriteLine("PASS stable finals / ordering / 100-line bound");
    return;
}
if (args.Length==2 && args[0]=="emit")
{
    byte[] wav=File.ReadAllBytes($".tools/voices/{args[1]}.wav");
    int offset = wav.AsSpan().IndexOf("data"u8)+8;
    int end=offset+BitConverter.ToInt32(wav,offset-4);
    for (int i=offset;i<end;i+=2)
    {
        short sample = BitConverter.ToInt16(wav,i);
        BitConverter.TryWriteBytes(wav.AsSpan(i),(short)(sample/200));
    }
    if (Console.ReadLine()=="play" && !PlaySound(wav,0,6)) throw new Exception("Playback failed");
    Console.ReadLine();
    return;
}
if (args.Contains("capture"))
{
    // A very low-level reference signal rendered by this test process only.
    // Silence from the capture interface is a failure, not a pass.
    using var process = Process.GetCurrentProcess();
    int frames=0, highest=0;
    Exception? failure = null;
    using var source = new ProcessCapture(process.Id, process.StartTime.ToFileTimeUtc(), data =>
    {
        foreach (short v in MemoryMarshal.Cast<byte, short>(data))
            highest = Math.Max(highest, Math.Abs((int)v));
        Interlocked.Increment(ref frames);
    }, e=>failure = e);
    source.Start();
    await Task.Delay(750);
    if (failure != null) throw failure;
    using var ms = new MemoryStream();
    using var writer = new BinaryWriter(ms);
    int samples = 9600;
    writer.Write("RIFF"u8); writer.Write(36+samples*2); writer.Write("WAVEfmt "u8);
    writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(16000);
    writer.Write(32000); writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8);
    writer.Write(samples*2);
    for(int i=0;i<samples;i++)
        writer.Write((short)(18*Math.Sin(2*Math.PI*180*i/16000)*Math.Sin(Math.PI*i/samples)));
    bool played=PlaySound(ms.ToArray(),0,0x0004|0x0002);
    await Task.Delay(400);
    Console.WriteLine($"WASAPI: playback={played} frames={frames} peak={highest}");
    if(failure != null) throw failure;
    if (!played || frames<5 || highest<1) throw new Exception("No loopback data");
    return;
}

if (args.Length > 0 && !args[0].StartsWith("--")) home = Path.GetFullPath(args[0]);
using var worker = new EngineClient();
var events = Channel.CreateUnbounded<Reply>();
var modelRoot = Environment.GetEnvironmentVariable("LT_TEST_MODELS");
var running = worker.RunAsync(home,args.Contains("--cpu"), r=>events.Writer.TryWrite(r),modelRoot);
var watch = Stopwatch.StartNew();
async Task<Reply> Receive()
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(155));
    Reply msg;
    do
    {
        var read = events.Reader.ReadAsync(deadline.Token).AsTask();
        if (await Task.WhenAny(read,running) == running)
        {
            await running;
            throw new Exception("Unexpected engine exit");
        }
        msg = await read;
        if (msg.Kind == "progress")
            Console.WriteLine($"{watch.Elapsed.TotalSeconds:F2} {msg.Stage} {msg.Generation} {msg.Device} {msg.Accelerator} {msg.Quality}");
    } while (msg.Kind == "progress");
    Console.WriteLine($"{watch.Elapsed.TotalSeconds:F2} {msg.Kind} {msg.Device} {msg.Pid} {msg.Final} {msg.Language} {msg.Original} / {msg.Chinese} {msg.Error} {msg.Quality} {msg.Accelerator} {msg.Fallback} {msg.TranslationMs}ms");
    if(msg.Kind=="error") throw new Exception("Engine error " + msg.Error);
    return msg;
}

void Send(int pid, int gen, int language, string key)
{
    byte[] wav = File.ReadAllBytes($".tools/voices/{key}.wav");
    int offset = wav.AsSpan().IndexOf("data"u8)+8;
    if (offset < 8 || BitConverter.ToInt32(wav,24)!=16000 || BitConverter.ToInt16(wav,22)!=1)
        throw new Exception("Expected mono 16 kHz");
    int length = BitConverter.ToInt32(wav,offset-4);
    for (int i=0; i<length; i+=1024)
    {
        var samples = new byte[1024];
        Buffer.BlockCopy(wav,offset+i,samples,0,Math.Min(1024,length-i));
        worker.Feed(pid,gen,language,samples);
    }
    for (int i=0; i<18;i++) worker.Feed(pid,gen,language,new byte[1024]);
}

if (args.Contains("--profiles"))
{
    int gen=0;
    foreach (int quality in new[]{0,1,2,0})
    {
        worker.Configure(++gen,0,quality);
        var ready=await Receive();
        if (ready.Kind!="ready" || ready.Generation!=gen || ready.Quality!=quality ||
            ready.Accelerator!=(quality==2 ? "hybrid":"cuda") || ready.Fallback!="")
            throw new Exception("Unexpected quality or device");
        for(int n=0;n<3;n++)
        {
            Send(23,gen,0,"en");
            Reply reply;
            do {
                reply=await Receive();
                if (reply.Kind!="caption") throw new Exception("Unexpected profile change");
            } while(!reply.Final);
            if (reply.Generation!=gen || reply.TranslationMs<=0 || !reply.Chinese.Contains("會議"))
                throw new Exception("Missing final metrics or stale caption");
        }
        using var info=Process.Start(new ProcessStartInfo("nvidia-smi",
            "-i 0 --query-gpu=memory.used --format=csv,noheader"){
            UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true})!;
        Console.WriteLine($"Profile {quality} total VRAM {info.StandardOutput.ReadToEnd().Trim()}");
    }
    Console.WriteLine("PASS live profile switching / real ASR and MT / metrics");
    return;
}

if(args.Contains("--loop"))
{
    static Process Player(string language)
    {
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"Checks.exe"))
        {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true
        };
        info.ArgumentList.Add("emit"); info.ArgumentList.Add(language);
        return Process.Start(info)!;
    }
    using var a=Player("en"); using var b=Player("ja");
    try
    {
        worker.Configure(1,2);
        if((await Receive()).Kind!="ready")throw new Exception();
        long start=watch.ElapsedMilliseconds;
        int peakA=0,peakB=0;
        Exception? failure=null;
        using var streamA = new ProcessCapture(a.Id,a.StartTime.ToFileTimeUtc(),f=>{
            foreach (var v in MemoryMarshal.Cast<byte,short>(f)) peakA=Math.Max(peakA,Math.Abs((int)v));
            worker.Feed(a.Id,1,2,f);
        },err=>failure=err);
        using var streamB = new ProcessCapture(b.Id,b.StartTime.ToFileTimeUtc(),f=>{
            foreach (var v in MemoryMarshal.Cast<byte,short>(f)) peakB=Math.Max(peakB,Math.Abs((int)v));
            worker.Feed(b.Id,1,2,f);
        },err=>failure=err);
        streamA.Start(); streamB.Start();
        await Task.Delay(500);
        int baseline = peakB;
        a.StandardInput.WriteLine("play");
        await Task.Delay(1200);
        var apps = Sources.List();
        Console.WriteLine($"Detected active source: {apps.Any(p=>p.Id==a.Id && p.Playing)}, A={peakA}, B={peakB}");
        if (!args.Contains("--signal-only") && !apps.Any(p=>p.Id==a.Id && p.Playing))
            throw new Exception("Playing session missing");
        // During silence the PCM16 sample-rate converter can dither by one LSB.
        if (baseline>2 || peakA<20 || peakB>Math.Max(1,baseline)) throw new Exception("Source isolation failed");
        b.StandardInput.WriteLine("play");
        var languages = new Dictionary<int,string>{{a.Id,"en"},{b.Id,"ja"}};
        while(languages.Count>0)
        {
            Reply msg=await Receive().WaitAsync(TimeSpan.FromSeconds(15));
            if(!msg.Final)continue;
            Console.WriteLine($"Final delay from VAD {DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()-msg.End} ms");
            if(!languages.Remove(msg.Pid,out var lang)||lang!=msg.Language||!msg.Chinese.Contains("會議"))
                throw new Exception("Incorrect speaker stream or transcript");
        }
        if(failure!=null) throw failure;
        Console.WriteLine($"PASS two simultaneous processes → loopback → VAD → ASR → MT ({watch.ElapsedMilliseconds-start} ms)");
    }
    finally
    {
        if(!a.HasExited)a.StandardInput.Close();
        if(!b.HasExited)b.StandardInput.Close();
    }
    return;
}
for (int mode=0;mode<3;mode++)
{
    int gen = mode+1;
    if (EngineClient.CheckInstallation(home,mode,modelRoot)!=null) throw new Exception("Missing runtime");
    worker.Configure(gen,mode);
    var ready=await Receive();
    if (ready.Kind!="ready" || ready.Quality!=0 ||
        ready.Accelerator!=(args.Contains("--cpu") ? "cpu" : "cuda"))
        throw new Exception("Expected ready on requested device");
    var expected = new Dictionary<int,string>();
    if(mode!=1)expected.Add(23,"en");
    if(mode!=0)expected.Add(41,"ja");
    foreach(var pair in expected) Send(pair.Key,gen,mode,pair.Value);
    while(expected.Count>0)
    {
        var r = await Receive();
        if(!r.Final)continue;
        if(r.Generation!=gen || !expected.Remove(r.Pid,out var language) || language!=r.Language
            || r.TranslationMs<=0 || string.IsNullOrWhiteSpace(r.Original) || !r.Chinese.Any(c=>c is >= '\u4e00' and <= '\u9fff'))
            throw new Exception("Unexpected result");
    }
    worker.Configure(100+gen,-1);
}
Console.WriteLine("PASS offline models / IPC / language control / multi-source");

[DllImport("winmm.dll",EntryPoint="PlaySoundW")]
static extern bool PlaySound(byte[] wave, nint module, uint flags);
