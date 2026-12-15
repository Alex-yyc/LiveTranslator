"""All inference runs with local files. Only the UI ever receives transcripts."""
import gc
import os
from pathlib import Path
import sys

for key in ("HF_HUB_OFFLINE", "HF_HUB_DISABLE_TELEMETRY", "TRANSFORMERS_OFFLINE"):
    os.environ[key] = "1"
os.environ["OMP_NUM_THREADS"] = "2"
os.environ["OPENBLAS_NUM_THREADS"] = "1"
os.environ["TOKENIZERS_PARALLELISM"] = "false"
os.environ["CUDA_CACHE_DISABLE"] = "1"

# CUDA loads some of its libraries dynamically. Scope both search paths to this worker.
handles = []
if sys.platform == "win32":
    packages = Path(sys.executable).parent / "Lib" / "site-packages"
    for folder in (packages / "nvidia").glob("*/bin"):
        handles.append(os.add_dll_directory(str(folder)))
        os.environ["PATH"] = str(folder) + os.pathsep + os.environ.get("PATH", "")

import ctranslate2 as ct
import numpy as np
from faster_whisper import WhisperModel
from faster_whisper.vad import get_vad_model
from translation import Translator


class Inference:
    def __init__(self, root: Path, force_cpu=False):
        self.root = root
        try:
            self.device = "cpu" if force_cpu or not ct.get_cuda_device_count() else "cuda"
        except (OSError, RuntimeError):
            self.device = "cpu"
        self.asr = None
        self.current = ""
        self.threads = min(4, max(1, (os.cpu_count() or 4) // 2))
        self.translator = Translator(root)
        self.vad = get_vad_model().session

    def select(self, mode, quality=0):
        self._select_speech(mode)
        self.translator.select(quality, self.device == "cuda")

    def _select_speech(self, mode):
        # Manual Japanese and auto detection share a multilingual model.
        name = "small.en" if mode == 0 else "small"
        if name == self.current:
            return
        if self.asr:
            self.asr.model.unload_model()
            self.asr = None
            self.current = ""
            gc.collect()
        path = self.root / name
        if not all((path / f).is_file() for f in ("model.bin", "tokenizer.json", "config.json")):
            raise FileNotFoundError(name)
        try:
            self._load(path)
        except (RuntimeError, OSError, ValueError):
            if self.device == "cpu":
                raise
            self.asr = None
            gc.collect()
            self.device = "cpu"
            self._load(path)
        self.current = name

    def _load(self, path):
        self.asr = WhisperModel(str(path), device=self.device, local_files_only=True,
                                compute_type="int8_float16" if self.device == "cuda" else "int8",
                                cpu_threads=self.threads, num_workers=1)
        # Force lazy GPU initialization before capturing the user's first sentence.
        if self.device == "cuda":
            self.asr.encode(np.zeros((80, 3000), dtype=np.float32))

    def recognize(self, audio, mode):
        # Quiet conference streams lose consonants at Whisper's log-mel floor.
        # Adjust only VAD-confirmed speech, never the speaker or application volume.
        peak = float(np.max(np.abs(audio)))
        if 0 < peak < 0.15:
            audio = audio * min(128.0, 0.55 / peak)
        language = "ja" if mode == 1 else "en"
        if mode == 2:
            _, _, scores = self.asr.detect_language(audio=audio)
            probabilities = dict(scores)
            if probabilities.get("ja", 0) > probabilities.get("en", 0):
                language = "ja"
        segments, _ = self.asr.transcribe(
            audio, language=language, task="transcribe", beam_size=2, temperature=0,
            condition_on_previous_text=False, without_timestamps=True, vad_filter=False,
            no_repeat_ngram_size=4, max_new_tokens=112,
        )
        text = "".join(s.text for s in segments if s.avg_logprob > -1.5).strip()
        return language, text
