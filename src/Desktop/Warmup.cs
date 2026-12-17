using System.Windows;
using System.Windows.Controls;

namespace LiveTranslator;

public partial class MainWindow
{
    private const int StartupSeconds = 150;
    private string warmSummary = "";
    private int warmSecond = -1;

    // A replacement worker shares the original budget. Check late replies as well as timer ticks.
    private bool ExpireWarmup()
    {
        if (state != Phase.Warming || Environment.TickCount64 - warmStarted < StartupSeconds * 1000)
            return false;
        Failure($"啟動超過 {StartupSeconds} 秒，已停止載入。請關閉占用資源的程式後重試。");
        return true;
    }

    private void ShowWarmup(Reply r)
    {
        string speech = Mode == 0 ? "Whisper small.en" : "Whisper small";
        string device = r.Accelerator switch { "hybrid" => "GPU + CPU", "cuda" => "GPU", _ => "CPU" };
        string model = $"Hy-MT3 {(r.Quality == 0 ? "1.8B" : "7B")} · {device}";
        var (step, title, detail) = r.Stage switch
        {
            "engine" => (0, "正在啟動本機引擎", "準備語音辨識與翻譯環境"),
            "configure" => (0, "正在套用翻譯設定", "確認模型與運算裝置"),
            "cuda" => (0, "正在初始化 GPU", "檢查 NVIDIA CUDA 裝置"),
            "speech" => (1, "正在載入語音辨識模型", speech + (r.Device=="cuda" ? " · GPU" : " · CPU")),
            "speech_warmup" => (1, "正在為語音辨識暖機", speech + " · GPU"),
            "service" => (2, "正在啟動翻譯服務並載入模型", model),
            "warmup" => (3, $"正在進行 {device} 翻譯暖機", model),
            _ => (-1, "", "")
        };
        if (step < 0) return;
        if (step >= 2) ModelHint.Text = model;
        WarmTitle.Text = title;
        WarmTarget.Text = detail;
        WarmNote.Text = step >= 2 && r.Accelerator == "cpu" && CpuOnly.IsChecked != true
            ? "GPU 無法完成載入，正在改用 CPU。"
            : step >= 2 && Quality != 0 && r.Quality == 0
                ? "7B 未能啟動，正在改用標準模式。"
                : CpuOnly.IsChecked == true ? "正在準備本機 CPU 翻譯。"
                : "第一次使用 GPU 可能需要較長時間。";
        for (int i = 0; i < WarmSteps.Children.Count; i++)
        {
            var row = (StackPanel)WarmSteps.Children[i];
            var bar = (Border)row.Children[0];
            var label = (TextBlock)row.Children[1];
            bar.Background = i <= step ? Accent : (System.Windows.Media.Brush)FindResource("Line");
            bar.Opacity = i < step ? 0.45 : 1;
            label.Foreground = i == step ? Accent : (System.Windows.Media.Brush)FindResource("Muted");
            label.FontWeight = i == step ? FontWeights.Bold : FontWeights.Normal;
        }
        warmSecond = -1;
        UpdateWarmClock();
        UpdateStatus();
    }

    private void UpdateWarmClock()
    {
        int elapsed = (int)((Environment.TickCount64 - warmStarted) / 1000);
        if (elapsed == warmSecond) return;
        warmSecond = elapsed;
        WarmTime.Text = $"已等待 {elapsed} 秒";
        warmSummary = $"{WarmTitle.Text} · {WarmTime.Text}";
        overlay?.Update(history.Lines.TakeLast(2).ToList(), warmSummary, streams.Count > 1);
    }
}
