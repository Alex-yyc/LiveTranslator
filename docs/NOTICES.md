# 聽譯 · 個人離線版使用的第三方元件

程式從本機資料夾讀取模型。Whisper 版本記錄在各自的 revision.txt，翻譯模型版本及雜湊記錄在 Models/Hy-MT3.json。建置與檔案雜湊檢查見 build/prepare.py。

## 模型

- [OpenAI Whisper](https://github.com/openai/whisper) · Copyright (c) 2022 OpenAI · [MIT](https://github.com/openai/whisper/blob/main/LICENSE)
- CTranslate2 格式的 [small.en](https://huggingface.co/Systran/faster-whisper-small.en) 及 [small](https://huggingface.co/Systran/faster-whisper-small)，由 SYSTRAN 發佈。
- [Silero VAD](https://github.com/snakers4/silero-vad) · Copyright (c) 2020-present Silero Team · [MIT](https://github.com/snakers4/silero-vad/blob/master/LICENSE)
- Tencent [Hy-MT3 1.8B](https://huggingface.co/tencent/Hy-MT3-1.8B-GGUF) 及 [Hy-MT3 7B](https://huggingface.co/tencent/Hy-MT3-7B-GGUF) 原版 Q4_K_M GGUF 翻譯模型，採用 [Apache License 2.0](Apache-2.0.txt)。

Whisper、faster-whisper、Silero VAD 及 llama.cpp 的 MIT 授權條文與著作權聲明見 [MIT-LICENSE.txt](MIT-LICENSE.txt)。

## 程式庫及執行環境

- [llama.cpp b13304](https://github.com/ggml-org/llama.cpp/releases/tag/b13304) · Copyright (c) 2023-2026 The ggml authors · [MIT](https://github.com/ggml-org/llama.cpp/blob/b13304/LICENSE)。Backend 目錄包含 Windows x64 CUDA 12.4 版推論元件、其配套的 NVIDIA CUDA 執行階段與 cuBLAS，以及 LLVM OpenMP 的 LICENSE-LLVM-OpenMP。NVIDIA 元件適用各自的 NVIDIA 授權。
- Microsoft .NET 10 與 WPF，資料見 [dotnet/runtime](https://github.com/dotnet/runtime) 及 [dotnet/wpf](https://github.com/dotnet/wpf)。
- Python 3.12 嵌入式執行環境，授權見 Runtime/LICENSE.txt。
- [Faster-Whisper](https://github.com/SYSTRAN/faster-whisper)、[CTranslate2](https://github.com/OpenNMT/CTranslate2)、[OpenCC](https://github.com/BYVoid/OpenCC)、SentencePiece、ONNX Runtime、NumPy、PyAV 及其他 Python 元件採用各自授權。元資料及套件附帶的授權位於 Runtime/Lib/site-packages 下各元件的 dist-info 資料夾。
- NVIDIA cuBLAS 及 cuDNN 隨本機 GPU 版安裝，適用各自的 NVIDIA 授權，詳見 Runtime/Lib/site-packages 下兩個 nvidia 組件的 dist-info/licenses 資料夾。

本套件供這兩部個人電腦本機使用。未隨附 OBS、Zoom 或測試用的合成語音。
