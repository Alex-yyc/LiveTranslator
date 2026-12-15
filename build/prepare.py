"""For the developer's Python 3.12 x64 on Windows. No system installation."""
import concurrent.futures as cf
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import zipfile
import shutil
import urllib.request
import time

ROOT = Path(__file__).resolve().parents[1]
TOOLS = ROOT / ".tools"
OUT = ROOT / "dist" / "LiveTranslator-1.1.0"
RUNTIME = OUT / "Runtime"
CACHE = TOOLS / "packages"
CURL = ["curl.exe", "-q", "-fLsS", "--retry", "3", "--connect-timeout", "20"]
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

def pip(*args):
    subprocess.run([sys.executable,"-m","pip","--disable-pip-version-check","install","--no-compile","--only-binary=:all:","--cache-dir", str(TOOLS/"pip"),"--target", str(RUNTIME/"Lib/site-packages"), *args],check=True)

def cuda():
    pip("--no-deps","nvidia-cublas-cu12==12.9.2.10","nvidia-cudnn-cu12==9.10.2.21")

def model(folder, repo, rev):
    out = OUT / "Models" / folder
    out.mkdir(parents=True, exist_ok=True)
    base = "https://huggingface.co/"
    url = base+"api/models/"+repo+"/revision/"+rev+"?blobs=true"
    info = json.loads(subprocess.check_output(CURL+[url]))
    print(repo,info["sha"],flush=True)
    for item in info["siblings"]:
        name=item["rfilename"]
        if name not in {"model.bin","config.json","vocabulary.txt","tokenizer.json","shared_vocabulary.json","sentencepiece.bpe.model","LICENSE","README.md","preprocessor_config.json"}:
            continue
        sha=item.get("lfs",{}).get("sha256")
        if name=="model.bin":
            sha = {
                "small": "3e305921506d8872816023e4c273e75d2419fb89b24da97b4fe7bce14170d671",
                "small.en": "62b2a45b05ee59acb4a5341b33ee35e041395d378d418a18acfe4c9e768ee37a"
            }[folder]
        download(base+repo+"/resolve/"+info["sha"]+"/"+name,out/name,sha)
        if item.get("size") and (out/name).stat().st_size!=item["size"]:
            raise ValueError(name+" incomplete")
    (out/"revision.txt").write_text(repo+"@"+info["sha"], encoding="ascii")

def translation(offline=False):
    # These are the exact Q4_K_M files used for the local comparison.
    weights = [
        ("1.8B","mt3","02969629feae5b30a9c084179517a5de188f8862",
         "bae6e591103654ff43ef0de7d1492f6e6df1f955505f6bb2cc52e86fc399a942"),
        ("7B","big","4447cb3fa166b0a9b7219fe942a7fa979ac46423",
         "e08a5098918c6615e1a84fbe714637237bfdc832e17761bdde4bb65878eb17c9"),
    ]
    archives = {
        "cudart-llama-bin-win-cuda-12.4-x64.zip":"8c79a9b226de4b3cacfd1f83d24f962d0773be79f1e7b75c6af4ded7e32ae1d6",
        "llama-b13304-bin-win-cuda-12.4-x64.zip":"5d35bc5d631b88859768ae503b15653533b0c1d65236a76dd5cfe05e9b150ef0",
    }
    def obtain(name, url, sha):
        path = TOOLS / "mt-eval" / name
        if not path.exists():
            path = CACHE / name
        if offline:
            with path.open("rb") as f:
                if hashlib.file_digest(f,"sha256").hexdigest()!=sha:
                    raise ValueError("Hash mismatch: "+name)
        else:
            download(url,path,sha)
        return path

    directory=OUT/"Models"
    directory.mkdir(exist_ok=True, parents=True)
    manifest=[]
    for size,key,rev,sha in weights:
        repo=f"tencent/Hy-MT3-{size}-GGUF"
        name=f"Hy-MT3-{size}-Q4_K_M.gguf"
        source=obtain(key+".gguf",f"https://huggingface.co/{repo}/resolve/{rev}/{name}",sha)
        shutil.copyfile(source,directory/name)
        manifest.append({"file":name,"repo":repo,"revision":rev,"sha256":sha})
        print("Verified and staged",name,flush=True)
    (directory/"Hy-MT3.json").write_text(json.dumps(manifest,indent=2),encoding="utf8")
    for name,sha in archives.items():
        path=obtain(name,"https://github.com/ggml-org/llama.cpp/releases/download/b13304/"+name,sha)
        with zipfile.ZipFile(path) as z:
            for f in z.namelist():
                if Path(f).name!=f:
                    continue
                if (f in ("llama-server.exe","LICENSE-LLVM-OpenMP") or
                    f.endswith(".dll") and f!="ggml-rpc.dll" and
                    (not f.endswith("-impl.dll") or f=="llama-server-impl.dll")):
                    z.extract(f,OUT/"Backend")

def reuse():
    """Offline upgrade of the build output only. Leave the 1.0 package intact."""
    previous=OUT.parent/"LiveTranslator"
    for folder in ["Runtime", "Models/small", "Models/small.en"]:
        shutil.copytree(previous/folder, OUT/folder, dirs_exist_ok=True,
                        ignore=shutil.ignore_patterns("__pycache__", "*.pyc"))
    translation(offline=True)

if __name__=="__main__":
    if sys.version_info[:2]!=(3,12) or sys.platform!="win32":
        raise SystemExit("Run with Windows x64 Python 3.12")
    CACHE.mkdir(parents=True,exist_ok=True)
    jobs = {"sdk":sdk,"runtime":runtime,"cuda":cuda,
        "small":lambda:model("small","Systran/faster-whisper-small","536b0662742c02347bc0e980a01041f333bce120"),
        "english":lambda:model("small.en","Systran/faster-whisper-small.en","d1d751a5f8271d482d14ca55d9e2deeebbae577f"),
        "translation":translation}
    if sys.argv[1:]==["reuse"]:
        reuse()
        sys.exit(0)
    with cf.ThreadPoolExecutor(max_workers=5) as pool:
        running={pool.submit(jobs[k]):k for k in (sys.argv[1:] or jobs)}
        failures=[]
        for f in cf.as_completed(running):
            if f.exception():
                failures.append(running[f])
                print("FAILED",running[f],str(f.exception()),flush=True)
            else:
                print("OK",running[f],flush=True)
        if failures:
            raise SystemExit("Failed tasks: "+", ".join(failures))
