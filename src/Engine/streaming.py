"""Per-source, sample-clocked utterance segmentation, independent of recognition speed."""
from collections import deque
from dataclasses import dataclass
import numpy as np


@dataclass
class Utterance:
    pid: int
    generation: int
    mode: int
    start: int
    end: int
    final: bool
    samples: np.ndarray


class Detector:
    """Silero v6 recurrent state and 64-sample lookback belong to one source only."""
    def __init__(self, session):
        self.session = session
        self.context = np.zeros(64, np.float32)
        self.h = np.zeros((1, 1, 128), np.float32)
        self.c = np.zeros_like(self.h)

    def score(self, samples):
        # A fixed gain at very low levels helps the VAD see the first syllable.
        # Silence (including PCM dither) stays silent. Retain the original for ASR.
        peak = float(np.max(np.abs(samples)))
        if peak < 0.0001:
            samples = np.zeros_like(samples)
        elif peak < 0.12:
            samples = samples * min(12.0, 0.12 / peak)
        inp = np.concatenate((self.context, samples))[None, :]
        out, self.h, self.c = self.session.run(None, {"input": inp, "h": self.h, "c": self.c})
        self.context = samples[-64:].copy()
        return float(out.item())


class Source:
    def __init__(self, detector, pid, generation, mode):
        self.detector = detector
        self.pid = pid
        self.generation = generation
        self.mode = mode
        self.before = deque(maxlen=13)
        self.frames = []
        self.hits = self.quiet = 0
        self.start = self.end = 0

    def feed(self, pcm, clock):
        # 512 mono samples at 16 kHz. A phrase ends after 480ms quiet or at a
        # bounded length. Emit replaceable previews while a speaker keeps going.
        samples = np.frombuffer(pcm, dtype="<i2").astype(np.float32) / 32768.0
        score = self.detector.score(samples)
        if not self.frames:
            if score < 0.50:
                self.before.append(samples)
                return None
            self.frames = list(self.before)
            self.start = clock - 32 * (len(self.frames) + 1)
            self.before.clear()
            self.quiet = self.hits = 0
        self.frames.append(samples)
        if score >= 0.32:
            self.quiet = 0
            self.hits += 1
            self.end = clock
        else:
            self.quiet += 1
        length = len(self.frames)
        limit = length >= 216
        final = self.quiet >= 15 or limit or (length >= 133 and self.quiet >= 7)
        if not final and (length not in (78, 148) or self.quiet >= 3):
            return None
        item = None
        if self.hits >= 5:
            item = Utterance(self.pid, self.generation, self.mode, self.start, self.end,
                             final, np.concatenate(self.frames))
        if final:
            if limit and self.quiet < 7:
                self.before.extend(self.frames[-7:])
            self.frames = []
        return item
