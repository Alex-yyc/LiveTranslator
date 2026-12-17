"""Private child-process pipes. Fixed-size PCM in, UTF-8 JSON lines out. No meeting logs."""
import json
from collections import deque
import os
from pathlib import Path
import struct
import sys
from threading import Condition, Thread
import time

HEADER = struct.Struct("<iiiq")   # pid, session generation, language mode, UTC milliseconds
SIZE = HEADER.size + 1024


class Work:
    """Keep capture independent of decode time. Supersede only provisional results."""
    def __init__(self):
        self.items = deque()
        self.cv = Condition()
        self.generation = -1
        self.skipped = False

    def reset(self, gen, mode, quality=0, allow_standard=True):
        with self.cv:
            self.items.clear()
            self.skipped = False
            self.generation = gen
            self.items.append((gen, mode, quality, allow_standard))
            self.cv.notify()

    def offer(self, item):
        with self.cv:
            for old in list(self.items):
                if not isinstance(old, tuple) and old.pid == item.pid and old.start == item.start:
                    self.items.remove(old)
            if not item.final and len(self.items) >= 2:
                return
            if len(self.items) >= 8:
                # Bound latency rather than building a transcript of stale audio.
                discarded = next((x for x in self.items if not isinstance(x, tuple) and not x.final), None)
                if discarded is None:
                    discarded = next(x for x in self.items if not isinstance(x, tuple))
                    self.skipped = True
                self.items.remove(discarded)
            self.items.append(item)
            self.cv.notify()

    def take(self):
        with self.cv:
            self.cv.wait_for(lambda: bool(self.items))
            result, notify = self.items.popleft(), self.skipped
            self.skipped = False
            return result, notify


def receive(pipe, jobs, session):
    from streaming import Source, Detector
    inputs = {}
    try:
        while True:
            packet = bytearray()
            while len(packet) < SIZE:
                block = pipe.read(SIZE - len(packet))
                if not block:
                    return
                packet.extend(block)
            pid, gen, mode, clock = HEADER.unpack_from(packet)
            if pid == 0:
                inputs.clear()
                # Byte 4 of the control payload disables fallback to an unverified model.
                quality, blocked = struct.unpack_from("<iB", packet, HEADER.size)
                jobs.reset(gen, mode, quality, not blocked)
                continue
            if gen != jobs.generation:
                continue
            if pid < 0:
                inputs.pop(-pid, None)
                continue
            if pid not in inputs:
                inputs[pid] = Source(Detector(session), pid, gen, mode)
            clip = inputs[pid].feed(packet[HEADER.size:], clock)
            if clip is not None:
                jobs.offer(clip)
    except (OSError, ValueError):
        return
    finally:
        jobs.reset(-1, -2)


def serve(root, force_cpu):
    def send(kind, **attrs):
        data = (json.dumps({"kind":kind, **attrs}, ensure_ascii=False) + "\n").encode()
        sys.stdout.buffer.write(data)
        sys.stdout.buffer.flush()

    from inference import Inference
    engine = Inference(root, force_cpu)
    mt = engine.translator

    def status(kind, generation):
        send(kind, generation=generation, device=engine.device, quality=mt.profile.quality,
             accelerator=mt.profile.device, fallback=mt.fallback)

    jobs = Work()
    Thread(target=receive, args=(sys.stdin.buffer, jobs, engine.vad), daemon=True).start()
    try:
        process(jobs, engine, send, status)
    finally:
        mt.close()


def process(jobs, engine, send, status):
    mt = engine.translator
    while True:
        item, skipped = jobs.take()
        if isinstance(item, tuple):
            gen, mode, quality, allow_standard = item
            if mode == -2:
                break
            if mode < 0:
                continue
            mt.allow_standard = allow_standard

            def progress(stage, **details):
                if gen == jobs.generation:
                    send("progress", generation=gen, stage=stage, **details)

            engine.select(mode, quality, progress=progress)
            if gen == jobs.generation:
                status("ready", gen)
            continue
        if skipped:
            send("overload", generation=item.generation)
        if jobs.generation != item.generation:
            continue
        if not item.final and time.time_ns() // 1_000_000 - item.end > 1800:
            continue
        language, original = engine.recognize(item.samples, item.mode)
        if item.generation != jobs.generation:
            continue
        previous = mt.profile
        start = time.perf_counter()
        chinese = mt.translate(original, language)
        milliseconds = round(1000 * (time.perf_counter() - start)) if original else 0
        if item.generation == jobs.generation:
            if previous != mt.profile:
                status("model", item.generation)
            send("caption", generation=item.generation, pid=item.pid,
                 start=item.start, end=item.end, final=item.final,
                 language=language, original=original, chinese=chinese, translationMs=milliseconds)
        del item


if __name__ == "__main__":
    root = (Path(sys.argv[sys.argv.index("--models") + 1]) if "--models" in sys.argv
            else Path(__file__).resolve().parents[1] / "Models")
    try:
        serve(root, "--cpu" in sys.argv)
    except BrokenPipeError:
        pass
    except Exception as exc:
        # Never forward exception messages that might contain recognized text.
        print(json.dumps({"kind":"error","error":type(exc).__name__}), flush=True)
        os._exit(1)
