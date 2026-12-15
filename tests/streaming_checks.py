"""Deterministic buffering checks against the packaged engine. No model download."""
import time
from streaming import Source, Utterance
from worker import Work


class Gate:
    def __init__(self):
        self.level=0

    def score(self, _):
        return self.level


def run():
    gate=Gate()
    a,b = [Source(gate,i,1,2) for i in (1,2)]
    events=0
    packet=bytes(1024)
    started=time.monotonic()
    for i in range(2*60*60*1000//32):
        gate.level=1 if i%313<273 else 0
        clip=a.feed(packet,i*32)
        assert len(a.frames)<=216 and len(a.before)<=13
        if clip is not None and clip.final:
            assert clip.pid==1 and 0<clip.samples.size<=512*216
            events+=1
        gate.level=0
        assert b.feed(packet,i*32) is None
    assert events>1000
    print("Two simulated hours of 32 ms frames; finalized",events,"in",round(time.monotonic()-started,1),"s")
    q=Work()
    def event(i,final=True): return Utterance(1,2,0,i,i+1,final,None)
    q.reset(2,0,2)
    q.offer(event(0,False))
    q.offer(event(0))
    assert len(q.items)==2
    assert q.take()[0]==(2,0,2,True)
    assert q.take()[0].final
    for i in range(16):q.offer(event(i))
    assert len(q.items)==8 and q.skipped
    q.reset(3,-1)
    assert list(q.items)==[(3,-1,0,True)]
    q.reset(4,1,1,False)
    assert q.take()[0]==(4,1,1,False)
    print("PASS silence isolation, bounded clips, superseded previews, overload, reset")


if __name__=="__main__":run()
