"""Concurrent NVENC stress with generated YUV frames. No camera, screen or audio capture."""
import av
from fractions import Fraction
import sys
import time
from pathlib import Path

def run(seconds):
    fps = 30
    codec = av.CodecContext.create("h264_nvenc","w")
    codec.width,codec.height = 1920,1080
    codec.time_base=Fraction(1,fps)
    codec.framerate=Fraction(fps,1)
    codec.pix_fmt="yuv420p"
    codec.options={"preset":"p5"}
    codec.bit_rate=5000000
    codec.open()
    count=late=0
    frame = av.VideoFrame(1920,1080,"yuv420p")
    frame.planes[1].update(bytes([104])*frame.planes[1].buffer_size)
    frame.planes[2].update(bytes([139])*frame.planes[2].buffer_size)
    levels=[bytes([level])*frame.planes[0].buffer_size for level in range(32,224,16)]
    start=time.perf_counter()
    for i in range(fps*seconds):
        elapsed=time.perf_counter()-start
        if elapsed-i/fps > 1/fps:
            late+=1
        time.sleep(max(0,i/fps-elapsed))
        frame.planes[0].update(levels[i%len(levels)])
        frame.pts=i
        count+=len(codec.encode(frame))
        if i==0:print("NVENC ready",flush=True)
    count+=len(codec.encode(None))
    print("NVENC 1080p30 generated",fps*seconds,"frames, encoded",count,"scheduled >1 frame late",late)
    assert count == fps*seconds

if __name__=="__main__":run(int(sys.argv[1]))
