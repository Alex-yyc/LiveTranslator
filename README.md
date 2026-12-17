# 聽譯 · Live Translator 1.3.2

Windows 11 x64 本機字幕工具。勾選一個或多個播放中的程式，將英文或日文翻成台灣繁體中文。預設手動英文，也能切換手動日文或英日自動偵測。可攜版包含執行環境，第一次使用可下載所需模型，也可直接匯入舊版檔案。安裝模型後可離線翻譯，無須 API 金鑰或外部服務。

## 使用

- 將 `LiveTranslator-1.3.2-Win11-x64.zip` 完整解壓縮到可寫入的新目錄，例如 `D:\Apps`，執行 `LiveTranslator.exe`。保留舊版即可隨時切回。ZIP 約 1.9 GB，內含 GPU 與 CPU 所需的執行環境。
- 預設使用 `LiveTranslator.exe` 旁的 `Models`。若已有 v1.2.0，按「模型管理 → 匯入模型 → 選擇資料夾」，選取舊版的 `Models`，確認勾選後按「匯入」。也可以自行複製整個 `Models` 到新版再啟動。
- 首次使用英文與標準模式，按「下載所需模型」即可安裝約 1.83 GB。下載前請預留空間。四個模型合計約 7.47 GB。
- 開啟 Zoom 等會議程式，在「音訊來源」旁按重新整理。勾選程式，選定來源語言，按「開始翻譯」。看到「翻譯中」後確認來源旁的音量表有反應。
- 懸浮字幕和主視窗共用最近 100 句。按「歷史紀錄」回主視窗。若啟用滑鼠穿透，按 **Ctrl + Alt + L** 或主視窗「解除穿透」復原。
- 暫停會停止收音並保留已確認的字幕，可變更來源再繼續。結束或關閉主視窗會清除字幕並停止引擎。要保留會議內容時請另外啟動 OBS。

## 設定與更新

v1.3.2 修正 GPU 首次暖機耗時較久時過早切換 CPU 的問題。按「開始翻譯」後可查看目前的啟動階段、使用的裝置及累計等待秒數。顯示「翻譯中」才會開始收音。會前可先啟動，等就緒後按「暫停翻譯」，保留已載入的模型和顯存。

- 由 v1.3.1 升級可匯入 [離線更新包](https://github.com/Alex-yyc/LiveTranslator/releases/download/v1.3.2/LiveTranslator-Update-1.3.2.zip)，只替換主程式與引擎。從 v1.3.0 升級可先匯入 v1.3.1，或直接使用新版完整包。
- 曾手動安裝 GPU 臨時修正的使用者，請先關閉程式，把自己新增的 <code>Engine/inference.py</code> 移到程式目錄之外，保留所有 <code>.pyc</code>。新版已內建修正。
- CUDA 編譯快取由 NVIDIA 驅動程式管理，沿用電腦上的自訂設定。快取存放編譯後的 GPU 程式碼。模型每次開啟仍要載入，語音、字幕和譯文不會寫入此快取。
- 服務載入最多等待 60 秒，每次探測最多 2 秒。首次翻譯暖機依序為標準 GPU 45 秒、高品質與省顯存 60 秒、CPU 30 秒。一般字幕請求維持 20 秒。一次啟動含自動重試合計最多 150 秒，就緒後立即開始收音。

**由 v1.2.0 升級請使用 [完整 Win11-x64.zip](https://github.com/Alex-yyc/LiveTranslator/releases/download/v1.3.2/LiveTranslator-1.3.2-Win11-x64.zip)**，解壓到新的資料夾後匯入現有模型。v1.3.0 是首次支援簽章更新的版本。

- 「設定 → 匯入更新包」可以直接選擇已從 Release 下載的 LiveTranslator-Update-版本.zip，無須解壓縮或連線。各更新包適用於上一個有簽章的版本。若跳版缺少某些元件，可依序匯入或使用最新完整包。1.3.0 的基準更新包用於同版驗證，無法直接套用到 1.2.0。
- 「設定 → 檢查更新」會使用電腦中已登入並有存取權的 [GitHub CLI](https://cli.github.com/manual/gh_release_download)。確認版本與大小後只下載異動的元件。程式不保存 GitHub 憑證，不自動檢查更新，也不會在翻譯或進行模型作業時安裝。
- 主程式、Engine、Python Runtime、GPU Backend、.NET 10 執行環境及更新程式各自有版本。程式比對已簽署的版本清單及 SHA-256，將更新和備份放在程式旁的 Backup。若替換檔案或重新啟動失敗，Updater.exe 會嘗試還原並啟動舊版。請保留足夠空間，更新時不要關機。新版穩定後，可在程式完全關閉時清理之前的備份。
- 關閉程式時會保存翻譯模式、語言、CPU、雙語、視窗位置及懸浮字幕設定。偏好寫入 Settings/preferences.json，唯讀時改存目前帳戶的本機應用程式資料夾。可在設定分頁關閉記憶功能。來源、會議音訊及字幕不會寫入設定。

![設定介面](docs/settings-1.3.png)

## 模型管理

「模型管理」常駐於主視窗頂端。啟動或重新掃描時會檢查模型內容，優先驗證英文與標準模式。切換頁面不會停止翻譯或清除字幕。手動選擇未安裝的語言或模式時，按「前往模型管理」可查看缺少的項目。

| 模型 | 用途 | 約需空間 |
|---|---|---:|
| Whisper small.en | 手動英文 | 486 MB |
| Whisper small | 手動日文、英日自動偵測 | 486 MB |
| Hy-MT3 1.8B Q4_K_M | 標準 | 1.35 GB |
| Hy-MT3 7B Q4_K_M | 高品質及省顯存共用 | 5.15 GB |

- 只有按「下載」或「續傳」才連線至 Hugging Face。來源固定在指定的版本，每個檔案都會驗證大小及 SHA-256。暫停或關閉會保留 `.lt-downloads` 中的下載進度，重新開啟後可按「續傳」。取消下載會清除該項的暫存檔。
- 匯入可選單一 GGUF 或資料夾。只複製上述相符的模型，Whisper 需同時具備 `model.bin`、`config.json`、`tokenizer.json`、`vocabulary.txt`。已安裝的模型會略過。檔案異常時先備份原檔，再用「管理」驗證或移除。
- 若預設資料夾唯讀，可變更位置。程式會複製現有模型，保留原始檔案。自訂位置記在目前帳戶的 `%LOCALAPPDATA%\LiveTranslator`，依程式所在路徑區分。選「還原預設」可恢復可攜配置。翻譯或暫停期間請先按「結束」再移除模型或更換位置。

![模型管理](docs/models-1.3.png)

## 翻譯模式

| 選項 | 翻譯模型 | 裝置與取捨 |
|---|---|---|
| 標準（預設） | Hy-MT3 1.8B | GPU 加速，兼顧速度和顯存。也支援僅用 CPU。 |
| 高品質 | Hy-MT3 7B | 全部模型層交給 GPU，6 GB 筆電也可以選。 |
| 省顯存 | Hy-MT3 7B | GPU 與 CPU 各處理 16 層，較慢。 |

切換時短暫停止收音並清除暫定字幕，保留已定稿的內容。7B 載入失敗或執行中斷時，若 1.8B 已安裝並驗證通過，會自動切回標準模式。單純速度慢時可手動切換。底部顯示整張 NVIDIA 顯示卡的顯存用量、定稿的翻譯耗時，以及含斷句、辨識和翻譯的末句延遲。

[使用與排錯](docs/使用說明.txt) · [第一版需求規格](Windows即時翻譯工具-第一版需求規格.md) · [第三方元件](docs/NOTICES.md) · [新版驗證](docs/驗證紀錄-1.3.2.md) · [模型比較](docs/會議翻譯模型實測.md)

### 介面預覽

以下畫面由 WPF 測試使用範例資料產生，未擷取使用者的桌面。

![暖機進度示意](docs/warmup-1.3.2.png)

![聽譯主視窗](docs/history-1.3.png)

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

首次建置會從 Microsoft、Python、PyPI、NuGet 及 GitHub 取得工具及相依套件。建置過程不下載翻譯或辨識模型。專案內的 `.tools` 存放 SDK、套件快取及測試資料。模型版本及檔案雜湊見 `src/Desktop/Models/ModelCatalog.cs`，Python 套件版本見 `build/python.lock`。完成後輸出到 `dist/LiveTranslator-1.3.2`。

已有完整建置環境及已還原的相依套件時，修改程式後可以離線重新發佈。若保有 v1.3.1、v1.3.0 或 v1.2.0 的本機建置目錄，可先執行一次 `python build/prepare.py reuse` 沿用原有的 Runtime 及 Backend。封裝時會排除 Models、個人設定和 pip 建立的命令列啟動器。請保留 NVIDIA 套件內的 bin 目錄。

```powershell
./build/build.ps1 -Prepared -NoZip
python -B tests/package_privacy.py
python build/package.py --previous dist/LiveTranslator-1.3.1/version.json
```

## 後續發版

- 本機開發建置可指定 -NoZip。正式簽署使用建立 v1.3.0 時的 Windows 帳戶和電腦，私鑰由 Windows CNG 以不可匯出方式保存。公開金鑰在 src/Update/ReleaseKey.cs。若金鑰遺失，需要另行產生金鑰及發布新的完整安裝包，已有安裝無法自動信任新金鑰。
- 發版前同步更新專案版本、發佈路徑、版本標示和 build/release-notes.txt。傳入 -Previous 指向前一版的 version.json，旁邊需有 version.sig。也可以直接執行 python build/package.py --previous dist/LiveTranslator-1.3.1/version.json 以保留未變更元件的版本。更新程式本身沒有變動時維持其專案版本。
- 發布 Release 時上傳完整 ZIP、離線更新 ZIP 及 dist/updates/v版本 內的 manifest.json、manifest.sig 和版號與本次發行相同的元件 ZIP。保留舊版元件以支援線上跨版更新。最後檢查 GitHub 上每個檔案的大小和雜湊，確認標籤指向指定提交。

## 執行驗證

請在上述建置完成後執行。實際推論與會議測試需要先備妥四個模型。下載來源測試 `--source-check` 需連網，僅讀取小型配套檔與各大型模型末尾的 128 位元組。測試語句由 Windows 英文語音與本機日文語音合成。日文合成套件只用於開發測試，依賴 Python 3.12 x64。測試不讀取真實會議錄音。

```powershell
$env:DOTNET_ROOT = "$PWD\.tools\dotnet"
$env:DOTNET_CLI_HOME = "$PWD\.tools\dotnethome"
$env:NUGET_PACKAGES = "$PWD\.tools\nuget"
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
python -m pip install --only-binary=:all: --target .tools/jatest pyopenjtalk-plus==0.4.1.post10
./tests/voices.ps1 -Python python
dotnet run --project tests/Update/UpdateChecks.csproj
dotnet build tests/Checks.csproj
dotnet build tests/UI/VisualCheck.csproj
$check = 'tests/bin/Debug/net10.0-windows/Checks.dll'
dotnet $check --catalog
dotnet $check --source-check
dotnet $check --history
dotnet $check
dotnet $check --cpu
dotnet $check --profiles
./dist/LiveTranslator-1.3.2/Runtime/python.exe -B tests/streaming_checks.py
./dist/LiveTranslator-1.3.2/Runtime/python.exe -B -X utf8 tests/warmup_checks.py
./dist/LiveTranslator-1.3.2/Runtime/python.exe -B -X utf8 tests/translation_checks.py --models
dotnet tests/UI/bin/Debug/net10.0-windows/VisualCheck.dll
dotnet tests/UI/bin/Debug/net10.0-windows/VisualCheck.dll --models
dotnet tests/UI/bin/Debug/net10.0-windows/VisualCheck.dll --settings
# 在保留 v1.3.1 建置目錄時驗證離線更新
dotnet tests/UI/bin/Debug/net10.0-windows/VisualCheck.dll --upgrade
# 選用。需要已登入 GitHub CLI
dotnet tests/UI/bin/Debug/net10.0-windows/VisualCheck.dll --online
```

以下測試會由本機測試程序播放極低音量的聲音，需有可用的 Windows 播放裝置，且允許查詢音訊工作階段。

```powershell
dotnet $check capture
dotnet $check --loop
dotnet tests/UI/bin/Debug/net10.0-windows/VisualCheck.dll --session
```

另可在第二個終端機同時執行 `./dist/LiveTranslator-1.3.2/Runtime/python.exe -B tests/encoder.py 38`，以合成畫面測試 H.264 NVENC，同時執行雙來源測試。這項測試不開啟或修改 OBS。
