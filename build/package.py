"""Package for the two personal Windows PCs. No dev files, recordings or test fixtures."""
from pathlib import Path
import argparse
import hashlib
import zipfile

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / "dist" / "LiveTranslator-1.1.0"
OUT = APP.parent / (APP.name+"-Win11-x64.zip")
TEMP = ROOT / ".tools" / "packaging-1.1.0.zip.partial"
STATIC = ("Models", "Runtime", "Backend")


def append(z, components):
    for top in components:
        files = top.rglob("*") if top.is_dir() else [top]
        for path in files:
            if not path.is_file() or "__pycache__" in path.parts or path.suffix == ".pyc":
                continue
            name = path.relative_to(APP.parent).as_posix()
            # GGUF is already quantized. Store directly, including 7B's >4 GiB entry.
            z.write(path, name, compress_type=zipfile.ZIP_STORED if path.suffix==".gguf" else None)
        if top.is_dir():
            print("Packed", top.name, flush=True)


def main():
    flags = argparse.ArgumentParser()
    flags.add_argument("--prepare", action="store_true", help="Stage immutable model/runtime directories")
    flags.add_argument("--finish", action="store_true", help="Finish after --prepare with the same dependencies")
    args = flags.parse_args()
    if not args.finish:
        with zipfile.ZipFile(TEMP,"w",zipfile.ZIP_DEFLATED,compresslevel=1) as z:
            append(z,[APP/folder for folder in STATIC])
    if args.prepare:
        return
    with zipfile.ZipFile(TEMP,"a",zipfile.ZIP_DEFLATED,compresslevel=1) as z:
        append(z, [f for f in APP.iterdir() if f.name not in STATIC])
    with zipfile.ZipFile(TEMP) as z:
        for name in ("LiveTranslator.exe","Engine/worker.py","Engine/translation.py","Runtime/python.exe",
                     "Models/small.en/model.bin","Models/small/model.bin","Models/Hy-MT3-1.8B-Q4_K_M.gguf",
                     "Models/Hy-MT3-7B-Q4_K_M.gguf","Backend/llama-server.exe","Backend/llama-server-impl.dll",
                     "Backend/ggml-cuda.dll","Backend/llama.dll","Backend/cublas64_12.dll",
                     "NOTICES.md","MIT-LICENSE.txt","Apache-2.0.txt"):
            z.getinfo(APP.name+"/"+name)
        bad = z.testzip()
        if bad:
            raise RuntimeError("Bad entry " + bad)
        print("CRC OK", len(z.filelist), "entries")
    TEMP.replace(OUT)
    with OUT.open("rb") as f:
        digest = hashlib.file_digest(f,"sha256").hexdigest()
    OUT.with_suffix(".zip.sha256").write_text(f"{digest}  {OUT.name}\n",encoding="ascii")
    print("Archive:",OUT,OUT.stat().st_size, digest)


if __name__ == "__main__":
    main()
