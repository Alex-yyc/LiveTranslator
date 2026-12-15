"""Portable distribution. Never package the user's models, downloads or settings."""
from pathlib import Path
import argparse
import hashlib
import zipfile

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / "dist" / "LiveTranslator-1.2.0"
OUT = APP.parent / (APP.name+"-Win11-x64.zip")
TEMP = ROOT / ".tools" / "packaging-1.2.0.zip.partial"
STATIC = ("Runtime", "Backend")
APP_FILES = {"LiveTranslator.exe", "LiveTranslator.deps.json", "LiveTranslator.runtimeconfig.json",
             "使用說明.txt", "NOTICES.md", "MIT-LICENSE.txt", "Apache-2.0.txt",
             "DOTNET-LICENSE.txt", "DOTNET-ThirdPartyNotices.txt"}


def append(z, components):
    for top in components:
        files = top.rglob("*") if top.is_dir() else [top]
        for path in files:
            if not path.is_file() or "__pycache__" in path.parts or path.suffix == ".pyc":
                continue
            if path.parent == APP/"Backend" and path.name in {"cublas64_12.dll", "cublasLt64_12.dll"}:
                continue
            name = path.relative_to(APP.parent).as_posix()
            if path.suffix.lower() in {".gguf", ".part", ".partial"}:
                raise ValueError("Unexpected model or partial download " + name)
            z.write(path, name)
        if top.is_dir():
            print("Packed", top.name, flush=True)


def main():
    flags = argparse.ArgumentParser()
    flags.add_argument("--prepare", action="store_true", help="Stage immutable runtime directories")
    flags.add_argument("--finish", action="store_true", help="Finish after --prepare with the same dependencies")
    args = flags.parse_args()
    if not args.finish:
        with zipfile.ZipFile(TEMP,"w",zipfile.ZIP_DEFLATED,compresslevel=1) as z:
            append(z,[APP/folder for folder in STATIC])
    if args.prepare:
        return
    with zipfile.ZipFile(TEMP,"a",zipfile.ZIP_DEFLATED,compresslevel=1) as z:
        append(z, [f for f in APP.iterdir() if
                   (f.is_file() and (f.suffix.lower() == ".dll" or f.name in APP_FILES))
                   or f.name in {"Engine", "zh-Hant", "en"}])
        z.mkdir(APP.name+"/Models/")
    with zipfile.ZipFile(TEMP) as z:
        for name in ("LiveTranslator.exe","Engine/worker.py","Engine/translation.py","Runtime/python.exe",
                     "Models/","LiveTranslator.dll","Backend/llama-server.exe","Backend/llama-server-impl.dll",
                     "Backend/ggml-cuda.dll","Backend/llama.dll","Runtime/Lib/site-packages/nvidia/cublas/bin/cublas64_12.dll",
                     "Runtime/Lib/site-packages/nvidia/cublas/bin/cublasLt64_12.dll",
                     "NOTICES.md","MIT-LICENSE.txt","Apache-2.0.txt"):
            z.getinfo(APP.name+"/"+name)
        if any(n.startswith(APP.name + "/Models/") and not n.endswith("/") for n in z.namelist()):
            raise ValueError("Personal model data in distribution")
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
