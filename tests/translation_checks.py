"""Only synthetic text. Use the published embedded Python with -B -X utf8."""
import os
import sys
import time
from pathlib import Path
import subprocess
import statistics
from unittest.mock import patch

from translation import Translator, LocalModel, STANDARD, QUALITY, HYBRID, Profile, TranslationError

ROOT = Path(os.environ.get("LT_TEST_MODELS") or Path(sys.executable).resolve().parents[1] / "Models")


class Stub:
    running = 0
    failed = set()

    def __init__(self, root, profile):
        self.profile = profile
        self.alive = False

    def start(self, *, progress=None):
        assert Stub.running == 0
        Stub.running += 1
        self.alive = True
        if self.profile in Stub.failed:
            raise TranslationError()

    def close(self):
        if self.alive:
            Stub.running -= 1
        self.alive = False

    def translate(self, text, lang):
        if self.profile in Stub.failed:
            raise TranslationError()
        return "会议"


def simulate():
    tx = Translator(ROOT, Stub)
    for mode in (STANDARD, QUALITY, HYBRID):
        tx.select(mode, True)
        assert tx.profile == Profile(mode, True)
        assert tx.profile.layers == ("16" if mode == HYBRID else "all")
        prior = tx.active
        tx.select(mode, True)
        assert tx.active is prior
    Stub.failed = {Profile(QUALITY, True)}
    tx.select(QUALITY, True)
    assert tx.profile == Profile(STANDARD, True) and tx.fallback == "load"
    tx.select(HYBRID, True)
    Stub.failed.add(Profile(HYBRID, True))
    assert tx.translate("A meeting", "en") == "會議"
    assert tx.profile == Profile(STANDARD, True) and tx.fallback == "runtime"
    Stub.failed.add(Profile(STANDARD, True))
    assert tx.translate("会議", "ja") == "會議"
    assert tx.profile == Profile(STANDARD, False) and tx.fallback == "cpu"
    tx.select(QUALITY, False)
    assert tx.profile == Profile(STANDARD, False) and tx.fallback == "nogpu"
    tx.close()
    tx.allow_standard = False
    try:
        tx.select(QUALITY, False)
        raise AssertionError("unverified standard fallback was loaded")
    except TranslationError:
        assert tx.active is None and Stub.running == 0
    tx.allow_standard = True
    Stub.failed.add(Profile(STANDARD, False))
    try:
        tx.select(QUALITY, True)
        raise AssertionError("no backend succeeded")
    except TranslationError:
        assert tx.active is None and Stub.running == 0
    print("PASS no double-load / GPU and CPU fallbacks / retry / all profiles unavailable")


def gpu_used():
    try:
        return int(subprocess.check_output(["nvidia-smi","-i","0","--query-gpu=memory.used",
                    "--format=csv,noheader,nounits"],creationflags=subprocess.CREATE_NO_WINDOW))
    except (OSError,subprocess.SubprocessError,ValueError):
        return None


def actual():
    tx = Translator(ROOT)
    before = gpu_used()
    readings = {}
    print("Initial VRAM MiB", before)
    try:
        for quality in (STANDARD, QUALITY, HYBRID):
            start = time.perf_counter()
            tx.select(quality, True)
            assert tx.profile == Profile(quality, True), (tx.profile, tx.fallback)
            launch = time.perf_counter()-start
            times = []
            examples = [
                ("I need a sweater.", "en", "毛衣"),
                ("We've moved the deadline up by two days.", "en", "提前"),
                ("会議は午後三時に始まります。", "ja", "會議"),
                ("The meeting starts at three o'clock this afternoon.", "en", "會議"),
            ]
            for n in range(3):
                for phrase, lang, word in examples:
                    tic = time.perf_counter()
                    result = tx.translate(phrase, lang)
                    times.append((time.perf_counter()-tic)*1000)
                    if not n:
                        print(quality, lang, result)
                    assert word in result, result
            assert tx.profile.quality == quality and not tx.fallback
            readings[quality] = gpu_used()
            print("quality", quality, "layers", tx.profile.layers, "MiB", readings[quality],
                  "startup", round(launch,2), "median ms", round(statistics.median(times),1))
        tx.active.proc.terminate()
        tx.active.proc.wait(5)
        assert "毛衣" in tx.translate("I need a sweater.", "en")
        assert tx.profile.quality == STANDARD and tx.fallback == "runtime"
        # Exercise missing weights without moving, renaming or modifying any files.
        with patch.object(LocalModel, "start", side_effect=FileNotFoundError()):
            tx.close()
            try:
                tx.select(QUALITY, True)
            except FileNotFoundError:
                assert tx.active is None
            else:
                raise AssertionError("Missing standard model not reported")
        def missing_7b(root, profile):
            return LocalModel(root/"not-installed" if profile.quality != STANDARD else root,profile)
        tx.factory = missing_7b
        tx.select(QUALITY, True)
        assert tx.profile == Profile(STANDARD, True) and tx.fallback == "missing"
        assert "毛衣" in tx.translate("sweater","en")
        if all(readings.values()):
            assert readings[HYBRID] < readings[QUALITY]
        print("PASS real models / bilingual test / killed backend / missing 7B")
    finally:
        tx.close()


if __name__ == "__main__":
    simulate()
    if "--models" in sys.argv:
        actual()
