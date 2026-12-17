"""Deterministic startup checks. Run with the packaged Python. No model weights needed."""
import os
from pathlib import Path
import sys
import unittest
from unittest.mock import patch

cache_settings = {k: os.environ.get(k) for k in ("CUDA_CACHE_PATH", "CUDA_CACHE_DISABLE", "CUDA_CACHE_MAXSIZE")}
import inference
import translation as mt
import worker


class Clock:
    now = 0.0

    def monotonic(self):
        return self.now

    def sleep(self, seconds):
        self.now += seconds


class Warmup(unittest.TestCase):
    def setUp(self):
        self.clock = Clock()
        self.enterContext(patch.object(mt, "time", self.clock))
        self.server = self.enterContext(patch.object(mt.subprocess, "Popen"))
        self.server.return_value.poll.return_value = None
        self.enterContext(patch.object(mt.socket, "socket"))
        self.enterContext(patch.object(Path, "is_file", return_value=True))
        self.enterContext(patch.object(mt.LocalModel, "_request", self.request_method()))
        self.calls = []
        self.steps = []
        self.ready = 30
        self.warmup = 31
        self.translator = mt.Translator(Path("."))
        self.addCleanup(self.translator.close)

    def request_method(self):
        def simulate(model, route, payload=None, timeout=mt.CAPTION_TIMEOUT):
            if route in ("/health", "/v1/models"):
                self.assertTrue(0 < timeout <= 2)
                if route == "/health":
                    return {"status": "ok"} if self.clock.now >= self.ready else {}
                return {"data": [{"id": model.alias}]}
            self.assertEqual(route, "/v1/chat/completions")
            warm = payload["messages"][0]["content"].endswith("Hello.")
            self.calls.append((model.profile.device, warm, timeout))
            seconds = self.warmup if warm and model.profile.gpu else 0.01
            self.clock.sleep(min(timeout, seconds))
            if seconds > timeout:
                raise TimeoutError
            return {"choices": [{"message": {"content": "ok"}}]}
        return simulate

    def report(self, stage, **details):
        self.steps.append(stage)
        self.assertLessEqual(details.keys(), {"quality", "accelerator", "device"})

    def test_cold_start_and_live_caption(self):
        self.translator.select(mt.STANDARD, True, progress=self.report)
        self.assertEqual(self.steps, ["service", "warmup"])
        self.assertEqual(self.translator.profile.device, "cuda")
        self.assertAlmostEqual(self.clock.now, 61, delta=0.13)
        self.translator.translate("test", "en")
        self.assertEqual(self.calls, [("cuda", True, 45), ("cuda", False, 20)])
        self.translator.select(mt.STANDARD, True, progress=self.report)
        self.assertEqual(len(self.calls), 2)  # Resume reuses the loaded model.

    def test_late_service_and_modes(self):
        self.ready = 55
        self.warmup = 55
        for mode, gpu in [(mt.QUALITY, True), (mt.HYBRID, True), (mt.STANDARD, False)]:
            self.translator.select(mode, gpu, progress=self.report)
            self.translator.translate("test", "ja")
        self.assertEqual([c[2] for c in self.calls], [60, 20, 60, 20, 30, 20])

    def test_service_expires_without_decoding(self):
        self.ready = 61
        with self.assertRaises(mt.ServiceTimeout):
            self.translator.select(mt.STANDARD, False)
        self.assertAlmostEqual(self.clock.now, 60)
        self.assertEqual(self.calls, [])

    def test_timeout_falls_back_once_per_profile(self):
        self.ready = 0
        self.warmup = 61
        self.translator.select(mt.QUALITY, True, progress=self.report)
        self.assertEqual(self.calls, [("cuda", True, 60), ("cuda", True, 45), ("cpu", True, 30)])
        self.assertEqual(self.steps, ["service", "warmup"] * 3)
        self.assertEqual(self.translator.fallback, "cpu")

    def test_cache_policy_is_inherited(self):
        self.translator.select(mt.STANDARD, True)
        child = self.server.call_args.kwargs["env"]
        for name, value in cache_settings.items():
            self.assertEqual(os.environ.get(name), value)
            self.assertEqual(child.get(name), value)

    def test_cpu_progress_and_generation(self):
        engine = inference.Inference.__new__(inference.Inference)
        engine.device, engine.current, engine.asr = "cpu", "", None
        engine.root, engine.threads, engine.translator = Path("."), 1, self.translator
        jobs = worker.Work()
        jobs.reset(5, 0)
        events = []

        def send(kind, **details):
            self.assertEqual(kind, "progress")
            self.assertEqual(details["generation"], 5)
            events.append(details["stage"])
            if details["stage"] == "service":
                jobs.reset(6, -2)

        with patch.object(inference, "WhisperModel"):
            worker.process(jobs, engine, send, lambda *_: self.fail("Stale ready"))
        self.assertEqual(events, ["speech", "service"])


if __name__ == "__main__":
    unittest.main()
