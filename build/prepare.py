"""For the developer's Python 3.12 x64 on Windows. No system installation."""
import hashlib
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile
import shutil
import urllib.request
import time

ROOT = Path(__file__).resolve().parents[1]
TOOLS = ROOT / ".tools"
OUT = ROOT / "dist" / "LiveTranslator-1.3.2"
RUNTIME = OUT / "Runtime"
CACHE = TOOLS / "packages"
SDK = "10.0.405"
SDK_HASH = "0f6f74b00a3a610520f722ae54ef00fdd5039df797eae23f42ed705a0d7d156759ca4aedbf888f5039d60d75e9a547e330e03e3f73a567a06c519fb09237c282"

def download(url, path, sha=None):
    def verify(p):
        if not sha:
            return True
        with p.open("rb") as stream:
            return hashlib.file_digest(stream, "sha512" if len(sha)==128 else "sha256").hexdigest() == sha
    if path.exists() and verify(path):
        return
    print("Downloading", path.name, flush=True)
    temp = path.with_suffix(path.suffix + ".partial")
    for attempt in range(3):
        try:
            with urllib.request.urlopen(url, timeout=100) as response, temp.open("wb") as f:
                shutil.copyfileobj(response, f, 1024*1024)
            break
        except OSError:
            if attempt == 2:
                raise
            time.sleep(3)
    if not verify(temp):
        raise RuntimeError("Hash mismatch: " + path.name)
    temp.replace(path)

def sdk():
    name = f"dotnet-sdk-{SDK}-win-x64.zip"
    if (TOOLS / "dotnet" / f"ready-{SDK}").exists():
        return
    download(f"https://builds.dotnet.microsoft.com/dotnet/Sdk/{SDK}/{name}", CACHE / name, SDK_HASH)
    with zipfile.ZipFile(CACHE / name) as archive:
        archive.extractall(TOOLS / "dotnet")
    (TOOLS / "dotnet" / f"ready-{SDK}").touch()

def runtime():
    name = "python-3.12.10-embed-amd64.zip"
    download("https://www.python.org/ftp/python/3.12.10/" + name, CACHE / name,
             "4acbed6dd1c744b0376e3b1cf57ce906f9dc9e95e68824584c8099a63025a3c3")
    with zipfile.ZipFile(CACHE / name) as archive:
        archive.extractall(RUNTIME)
    (RUNTIME / "python312._pth").write_text("python312.zip\n.\nLib/site-packages\n../Engine\n", encoding="ascii")
    pip("-r", str(ROOT / "build/requirements.txt"), "-c", str(ROOT / "build/python.lock"))

def copy_runtime(source, destination, packages):
    # pip launchers embed the build interpreter path. Nested NVIDIA bin directories are required.
    def skip(folder, names):
        ignored = shutil.ignore_patterns("__pycache__", "*.pyc", ".cuda-cache")(folder, names)
        if Path(folder) == packages:
            ignored.update(n for n in names if n.casefold() == "bin")
        return ignored
    shutil.copytree(source, destination, dirs_exist_ok=True, ignore=skip)


def pip(*args):
    with tempfile.TemporaryDirectory(dir=TOOLS) as staging:
        subprocess.run([sys.executable, "-m", "pip", "--disable-pip-version-check", "install",
                        "--no-compile", "--only-binary=:all:", "--cache-dir", str(TOOLS/"pip"),
                        "--target", staging, *args], check=True)
        copy_runtime(Path(staging), RUNTIME/"Lib/site-packages", Path(staging))


def cuda():
    pip("--no-deps","nvidia-cublas-cu12==12.9.2.10","nvidia-cudnn-cu12==9.10.2.21")

def backend():
    archives = {
        "cudart-llama-bin-win-cuda-12.4-x64.zip":"8c79a9b226de4b3cacfd1f83d24f962d0773be79f1e7b75c6af4ded7e32ae1d6",
        "llama-b13304-bin-win-cuda-12.4-x64.zip":"5d35bc5d631b88859768ae503b15653533b0c1d65236a76dd5cfe05e9b150ef0",
    }
    def obtain(name, url, sha):
        path = TOOLS / "mt-eval" / name
        if not path.exists():
            path = CACHE / name
        download(url,path,sha)
        return path

    (OUT / "Models").mkdir(exist_ok=True, parents=True)
    for name,sha in archives.items():
        path=obtain(name,"https://github.com/ggml-org/llama.cpp/releases/download/b13304/"+name,sha)
        with zipfile.ZipFile(path) as z:
            for f in z.namelist():
                if Path(f).name!=f:
                    continue
                if (f in ("llama-server.exe","LICENSE-LLVM-OpenMP") or
                    f.endswith(".dll") and f not in ("ggml-rpc.dll","cublas64_12.dll","cublasLt64_12.dll") and
                    (not f.endswith("-impl.dll") or f=="llama-server-impl.dll")):
                    z.extract(f,OUT/"Backend")

def reuse():
    """Copy only the runtime and backend from an existing build."""
    for version in ("1.3.1", "1.3.0", "1.2.0"):
        previous = OUT.parent / ("LiveTranslator-" + version)
        if (previous/"Runtime/python.exe").is_file() and (previous/"Backend/llama-server.exe").is_file():
            break
    else:
        raise FileNotFoundError("No earlier runtime to reuse. Run prepare.py runtime cuda backend.")
    copy_runtime(previous/"Runtime", RUNTIME, previous/"Runtime/Lib/site-packages")
    shutil.copytree(previous/"Backend", OUT/"Backend", dirs_exist_ok=True,
                    ignore=shutil.ignore_patterns("__pycache__", "*.pyc", "cublas64_12.dll", "cublasLt64_12.dll"))
    (OUT/"Models").mkdir(exist_ok=True)

if __name__=="__main__":
    if sys.version_info[:2]!=(3,12) or sys.platform!="win32":
        raise SystemExit("Run with Windows x64 Python 3.12")
    CACHE.mkdir(parents=True,exist_ok=True)
    jobs = {"sdk":sdk, "runtime":runtime, "cuda":cuda, "backend":backend, "reuse":reuse}
    # Both pip operations write to site-packages. Run them sequentially.
    for key in sys.argv[1:] or ["sdk","runtime","cuda","backend"]:
        if key not in jobs:
            raise SystemExit("Unknown build task: "+key)
        jobs[key]()
        print("OK",key,flush=True)
