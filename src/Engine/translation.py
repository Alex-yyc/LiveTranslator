"""Local Hy-MT3 translation. A single private llama.cpp process owns one model."""
from dataclasses import dataclass
import http.client
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import time

import opencc

STANDARD, QUALITY, HYBRID = range(3)
SMALL = "Hy-MT3-1.8B-Q4_K_M.gguf"
LARGE = "Hy-MT3-7B-Q4_K_M.gguf"
# Both pinned GGUFs have 32 transformer blocks. Keep the remaining blocks
# and output layer on the CPU for the 6 GB profile.
HYBRID_LAYERS = 16
SERVICE_TIMEOUT = 60
PROBE_TIMEOUT = 2
CAPTION_TIMEOUT = 20
LOCAL = "127.0.0.1"
PROMPT = "將以下商務會議中的{lang}發言翻譯成繁體中文（台灣），只輸出譯文，不要額外解釋。\n\n"


@dataclass(frozen=True)
class Profile:
    quality: int
    gpu: bool

    @property
    def model(self):
        return SMALL if self.quality == STANDARD else LARGE

    @property
    def layers(self):
        if not self.gpu:
            return "0"
        return str(HYBRID_LAYERS) if self.quality == HYBRID else "all"

    @property
    def device(self):
        if not self.gpu:
            return "cpu"
        return "hybrid" if self.quality == HYBRID else "cuda"

    @property
    def warmup_timeout(self):
        if not self.gpu:
            return 30
        return 45 if self.quality == STANDARD else 60


class TranslationError(Exception):
    """A local backend failure. Never attach a caption or a response to this error."""


class ServiceTimeout(TranslationError):
    pass


class WarmupTimeout(TranslationError):
    pass


def no_progress(stage, **fields):
    pass


class LocalModel:
    def __init__(self, root: Path, profile: Profile):
        self.profile = profile
        self.binary = Path(__file__).resolve().parents[1] / "Backend" / "llama-server.exe"
        self.weights = root / profile.model
        self.proc = None
        self.key = secrets.token_hex(32)
        self.alias = secrets.token_hex(16)

    @property
    def alive(self):
        return self.proc is not None and self.proc.poll() is None

    def start(self, *, progress=no_progress):
        if not self.weights.is_file():
            raise FileNotFoundError(self.weights.name)
        if not self.binary.is_file():
            raise TranslationError()
        with socket.socket() as sock:
            sock.bind((LOCAL, 0))
            self.port = sock.getsockname()[1]
        # Ignore global llama.cpp server settings. No remote provider, web UI,
        # log file, slot export, prompt reuse, browser integration or proxy.
        env = {k:v for k,v in os.environ.items() if not k.upper().startswith(("LLAMA_", "GGML_"))}
        # ASR and MT share the packaged CUDA 12 cuBLAS binaries.
        blas = self.binary.parents[1] / "Runtime/Lib/site-packages/nvidia/cublas/bin"
        env["PATH"] = str(blas) + os.pathsep + env.get("PATH", "")
        env["LLAMA_API_KEY"] = self.key
        args = [
            str(self.binary), "-m", str(self.weights), "--alias", self.alias,
            "--offline", "--host", LOCAL, "--port", str(self.port),
            "--cors-origins", "localhost", "--no-ui", "--no-slots", "--log-disable",
            "--cache-ram", "0", "--no-cache-prompt", "--no-cache-idle-slots",
            "--parallel", "1", "--ctx-size", "1024", "--threads-http", "2",
            "--threads", "4", "--threads-batch", "4", "--reasoning", "off",
            "--device", "CUDA0" if self.profile.gpu else "none",
            "--fit", "off", "--gpu-layers", self.profile.layers,
        ]
        progress("service", quality=self.profile.quality, accelerator=self.profile.device)
        self.proc = subprocess.Popen(args, cwd=self.binary.parent, env=env,
                                     stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                     stderr=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW)
        self._wait_for_service()
        # A cold first decode gets its own budget. Never submit it again in the probe loop.
        progress("warmup", quality=self.profile.quality, accelerator=self.profile.device)
        try:
            self.translate("Hello.", "en", timeout=self.profile.warmup_timeout)
        except TimeoutError as exc:
            raise WarmupTimeout() from exc

    def _wait_for_service(self):
        deadline = time.monotonic() + SERVICE_TIMEOUT

        def remaining():
            left = deadline - time.monotonic()
            if left <= 0:
                raise ServiceTimeout()
            return left

        while self.alive:
            try:
                if self._request("/health", timeout=min(PROBE_TIMEOUT, remaining())).get("status") == "ok":
                    models = self._request("/v1/models", timeout=min(PROBE_TIMEOUT, remaining())).get("data", [])
                    remaining()
                    if not any(m.get("id") == self.alias for m in models):
                        raise TranslationError()
                    return
            except (ConnectionError, socket.timeout, http.client.HTTPException):
                pass
            time.sleep(min(0.12, remaining()))
        raise TranslationError()

    def _request(self, route, payload=None, timeout=CAPTION_TIMEOUT):
        if not self.alive:
            raise TranslationError()
        # One connection per sentence avoids reusing an expired keep-alive after silence.
        conn = http.client.HTTPConnection(LOCAL, self.port, timeout=timeout)
        headers = {"Authorization":"Bearer "+self.key, "Content-Type":"application/json"}
        try:
            body = json.dumps(payload, ensure_ascii=False).encode("utf-8") if payload is not None else None
            conn.request("GET" if body is None else "POST", route, body, headers)
            response = conn.getresponse()
            if response.status == 503 and route == "/health":
                return {}
            if response.status != 200:
                raise TranslationError()
            return json.loads(response.read())
        finally:
            conn.close()

    def translate(self, text, language, *, timeout=CAPTION_TIMEOUT):
        prompt = PROMPT.format(lang="日文" if language == "ja" else "英文") + text
        result = self._request("/v1/chat/completions", {
            "model":self.alias, "messages":[{"role":"user", "content":prompt}],
            "max_tokens":128, "temperature":0, "seed":1234, "cache_prompt":False,
            "stream":False, "chat_template_kwargs":{"enable_thinking":False},
        }, timeout=timeout)
        output = result["choices"][0]["message"]["content"]
        if not isinstance(output, str) or not output.strip():
            raise TranslationError()
        return output.strip()

    def close(self):
        if self.alive:
            self.proc.terminate()
            self.proc.wait(timeout=5)
        self.proc = None


# Failures from process startup, local transport, and malformed backend replies.
FAILURES = (OSError, http.client.HTTPException, TranslationError, subprocess.SubprocessError,
            ValueError, TypeError, AttributeError, KeyError, IndexError)


class Translator:
    def __init__(self, root, factory=LocalModel):
        self.root = root
        self.factory = factory
        self.allow_standard = True
        self.active = None
        self.fallback = ""
        self.converter = opencc.OpenCC("s2twp")

    def close(self):
        if self.active is not None:
            self.active.close()
            self.active = None

    @property
    def profile(self):
        return self.active.profile

    def _load(self, profile, progress=no_progress):
        if self.active and self.profile == profile and self.active.alive:
            return
        self.close()  # Never hold both model sizes in memory.
        candidate = self.factory(self.root, profile)
        try:
            candidate.start(progress=progress)
        except Exception:
            candidate.close()
            raise
        self.active = candidate

    def select(self, quality, gpu, *, progress=no_progress):
        if quality not in (STANDARD, QUALITY, HYBRID):
            raise ValueError("Unknown translation profile")
        self.fallback = ""
        if quality != STANDARD:
            if gpu:
                try:
                    self._load(Profile(quality, True), progress)
                    return
                except FileNotFoundError:
                    self.fallback = "missing"
                except FAILURES:
                    self.fallback = "load"
            else:
                self.fallback = "nogpu"
        self._standard(gpu, progress)

    def _standard(self, gpu, progress=no_progress):
        if not self.allow_standard:
            raise TranslationError()
        if gpu:
            try:
                self._load(Profile(STANDARD, True), progress)
                return
            except FileNotFoundError:
                raise
            except FAILURES:
                self.fallback = "cpu"
        self._load(Profile(STANDARD, False), progress)

    def translate(self, text, language):
        if not text:
            return ""
        try:
            translated = self.active.translate(text, language)
        except FAILURES:
            old = self.profile
            if not old.gpu:
                raise
            self.close()
            self.fallback = "runtime" if old.quality != STANDARD else "cpu"
            self._standard(old.quality != STANDARD)
            translated = self.active.translate(text, language)
        return self.converter.convert(translated)
