# 聽譯 · Live Translator 1.1.0

Windows 11 x64 本機字幕工具。勾選一個或多個播放中的程式，將英文或日文翻成台灣繁體中文。預設手動英文，也能切換手動日文或英日自動偵測。模型隨可攜版提供，日常使用無須網路、API 金鑰或外部服務。

## 使用

- 本機可直接執行 [LiveTranslator.exe](dist/LiveTranslator-1.1.0/LiveTranslator.exe)。
- 帶到另一台電腦時，請複製 [完整 ZIP](dist/LiveTranslator-1.1.0-Win11-x64.zip) 並完整解壓縮到新目錄。壓縮檔約 9.7 GB，解壓縮約 11.1 GB。建議存放於短路徑，如 D:\Apps。保留舊資料夾即可隨時切回 1.0。
- 開啟 Zoom 等會議程式，在「音訊來源」旁按重新整理。勾選程式，選定來源語言，按「開始翻譯」。看到「翻譯中」後確認來源旁的音量表有反應。
- 懸浮字幕和主視窗共用最近 100 句。按「歷史紀錄」回主視窗。若啟用滑鼠穿透，按 **Ctrl + Alt + L** 或主視窗「解除穿透」復原。
- 暫停會停止收音並保留已確認的字幕，可變更來源再繼續。結束或關閉主視窗會清除字幕並停止引擎。要保留會議內容時請另外啟動 OBS。

## 翻譯模式

| 選項 | 翻譯模型 | 裝置與取捨 |
|---|---|---|
| 標準（預設） | Hy-MT3 1.8B | GPU 加速，兼顧速度和顯存。也支援僅用 CPU。 |
| 高品質 | Hy-MT3 7B | 全部模型層交給 GPU，6 GB 筆電也可以選。 |
| 省顯存 | Hy-MT3 7B | GPU 與 CPU 各處理 16 層，較慢。 |

切換時短暫停止收音並清除暫定字幕，保留已定稿的內容。7B 缺檔、載入失敗或執行中斷時自動切回標準模式。單純速度慢時可手動切換。底部顯示整張 NVIDIA 顯示卡的顯存用量、定稿的翻譯耗時，以及含斷句、辨識和翻譯的末句延遲。

[使用與排錯](docs/使用說明.txt) · [第一版需求規格](Windows即時翻譯工具-第一版需求規格.md) · [第三方元件](docs/NOTICES.md) · [新版驗證](docs/驗證紀錄-1.1.md) · [模型比較](docs/會議翻譯模型實測.md)

### 介面預覽

以下畫面由 WPF 測試使用範例資料產生，未擷取使用者的桌面。

![聽譯主視窗](docs/history-1.1.png)

![懸浮字幕](docs/overlay.png)

## 執行架構

- `src/Desktop` 包含 C#、.NET 10 及 WPF 桌面程式。每個選定程序使用獨立的 WASAPI Process Loopback 擷取執行緒，收取 16 kHz 單聲道 PCM16。應用程式及其子程序可能共用音訊，無法保證分離同程式的分頁。
- `src/Engine` 包含離線 Python 引擎。每個來源有自己的 Silero VAD 狀態。英文使用 Whisper small.en，日文與自動模式使用 Whisper small。辨識優先走 GPU。翻譯根據辨識語言指定英語或日語商務會議提示，使用本機 Hy-MT3 Q4_K_M，最後以 OpenCC 轉為台灣繁體中文。
- `src/Engine/translation.py` 控制單一 llama.cpp b13304 子程序。只使用 127.0.0.1、隨機連接埠及每次啟動重新產生的存取金鑰。禁用網頁介面、提示快取、日誌和線上模型下載。引擎由 Windows 程序群組管理，結束翻譯時一併關閉。
- 主程式透過子程序的標準輸入及輸出傳送音訊和 JSON 字幕。沒有常駐網路服務。每個 32 ms 音訊封包包含 20 位元組的標頭及 1,024 位元組的 PCM。切換或暫停會遞增識別碼，以略過舊結果。負載過重時優先省略暫定字幕，若必須捨棄已累積的片段，會在主視窗提示。
- 程式只在開始翻譯後擷取勾選的來源。模型由本機路徑載入，缺少模型時顯示提示。測試音訊和建置工具不包含在可攜版中。

## 開發與建置

一般使用者直接使用可攜版即可。若要從原始碼建置，請用 Windows 11 x64、PowerShell 7 和具備 pip 的 Python 3.12 x64，在專案根目錄執行以下指令。

```powershell
./build/build.ps1 -Python python
```

首次建置會從 Microsoft、Python、PyPI、NuGet、GitHub 及 Hugging Face 取得工具、相依套件與模型。專案內的 `.tools` 存放 SDK、套件快取及測試資料。固定的模型版本及主要檔案雜湊見 `build/prepare.py`，Python 套件版本見 `build/python.lock`。完成後輸出到 `dist/LiveTranslator-1.1.0`。

已有完整建置環境及已還原的相依套件時，修改程式後可以離線重新發佈。若只有舊版的本機建置目錄和上次實測的模型快取，可先執行一次 `python build/prepare.py reuse`，重用原本的語音模型及 Python 執行環境並驗證兩款新翻譯模型。

```powershell
./build/build.ps1 -Prepared -NoZip
python build/package.py
```

## 執行驗證

請在上述建置完成後執行。測試語句由 Windows 英文語音與本機日文語音合成。日文合成套件只用於開發測試，依賴 Python 3.12 x64。測試不讀取真實會議錄音。

```powershell
$env:DOTNET_ROOT = "$PWD\.tools\dotnet"
$env:DOTNET_CLI_HOME = "$PWD\.tools\dotnethome"
$env:NUGET_PACKAGES = "$PWD\.tools\nuget"
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
python -m pip install --only-binary=:all: --target .tools/jatest pyopenjtalk-plus==0.4.1.post10
./tests/voices.ps1 -Python python
dotnet build tests/Checks.csproj
dotnet build tests/UI/VisualCheck.csproj
$check = 'tests/bin/Debug/net10.0-windows/Checks.dll'
dotnet $check --history
dotnet $check
dotnet $check --cpu
dotnet $check --profiles
./dist/LiveTranslator-1.1.0/Runtime/python.exe -B tests/streaming_checks.py
./dist/LiveTranslator-1.1.0/Runtime/python.exe -B -X utf8 tests/translation_checks.py --models
dotnet tests/UI/bin/Debug/net10.0-windows/VisualCheck.dll
```

以下測試會由本機測試程序播放極低音量的聲音，需有可用的 Windows 播放裝置，且允許查詢音訊工作階段。

```powershell
dotnet $check capture
dotnet $check --loop
dotnet tests/UI/bin/Debug/net10.0-windows/VisualCheck.dll --session
```

另可在第二個終端機同時執行 `./dist/LiveTranslator-1.1.0/Runtime/python.exe -B tests/encoder.py 38`，以合成畫面測試 H.264 NVENC，同時執行雙來源測試。這項測試不開啟或修改 OBS。
