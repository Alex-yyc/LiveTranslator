"""Produce the portable ZIP and deterministic update modules from the same allowlisted inputs."""
from pathlib import Path
import argparse
import hashlib
import json
import shutil
import subprocess
import zipfile

ROOT = Path(__file__).resolve().parents[1]
VERSION = "1.3.2"
APP = ROOT / "dist" / ("LiveTranslator-" + VERSION)
FULL = APP.parent / (APP.name + "-Win11-x64.zip")
ASSETS = APP.parent / "updates" / ("v" + VERSION)
WORK = ROOT / ".tools" / ("packaging-" + VERSION)
STATIC = ("Runtime", "Backend")
CORE = ("App", "Engine", "Framework", "Updater")
APP_FILES = {"LiveTranslator.exe", "LiveTranslator.dll", "LiveTranslator.deps.json",
             "LiveTranslator.runtimeconfig.json", "NOTICES.md", "使用說明.txt", "Apache-2.0.txt", "MIT-LICENSE.txt"}
UPDATER = {"Updater.exe", "Updater.dll", "Updater.deps.json", "Updater.runtimeconfig.json"}


def digest(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def pip_launcher(name):
    return name.replace("\\", "/").casefold().startswith("runtime/lib/site-packages/bin/")


def check_static_archive(archive, groups):
    # --finish can reuse an archive prepared before this privacy fix.
    with zipfile.ZipFile(archive) as z:
        in_archive = any(pip_launcher(name.partition("/")[2]) for name in z.namelist())
        if any(".cuda-cache" in Path(name).parts for name in z.namelist()):
            raise ValueError("Cached build contains driver data. Run --prepare again.")
    if in_archive or any(pip_launcher(name) for part in groups for name in part["files"]):
        raise ValueError("Cached build contains pip launchers. Run --prepare again.")


def inventory(module):
    if module == "App":
        return sorted(APP / f for f in APP_FILES)
    if module == "Updater":
        return sorted(APP / f for f in UPDATER)
    if module == "Framework":
        return sorted([f for f in APP.glob("*.dll") if f.name not in APP_FILES | UPDATER] +
                      [APP/"DOTNET-LICENSE.txt", APP/"DOTNET-ThirdPartyNotices.txt"] +
                      list(APP.glob("zh-Hant/*.dll")) + list(APP.glob("en/*.dll")))
    if module == "Engine":
        return [APP/"Engine"/(n + ".pyc") for n in ("worker","streaming","inference","translation")]
    return sorted(f for f in (APP/module).rglob("*") if f.is_file()
                  and "__pycache__" not in f.parts and ".cuda-cache" not in f.parts and f.suffix != ".pyc"
                  and not pip_launcher(f.relative_to(APP).as_posix()))


def put(z, file, name):
    info = zipfile.ZipInfo(name, date_time=(2026, 1, 1, 0, 0, 0))
    info.compress_type = zipfile.ZIP_DEFLATED
    info.file_size = file.stat().st_size
    info._compresslevel = 1
    with file.open("rb") as src, z.open(info, "w") as dst:
        shutil.copyfileobj(src, dst, 1024*1024)


def pack(module, full):
    path = ASSETS / f"LiveTranslator-{module}-{VERSION}.zip"
    files = inventory(module)
    if not files:
        raise ValueError("Empty module " + module)
    names = [f.relative_to(APP).as_posix() for f in files]
    with zipfile.ZipFile(path, "w") as z:
        for file,name in zip(files,names):
            if file.suffix.lower() in {".gguf",".part",".partial",".wav",".pdb"} or file.is_symlink():
                raise ValueError("Unexpected input " + name)
            put(z,file,name)
            put(full,file,APP.name+"/"+name)
    with zipfile.ZipFile(path) as z:
        if z.testzip():
            raise ValueError(module+" integrity check")
    print(module, len(names), path.stat().st_size, flush=True)
    return dict(id=module,version=VERSION,size=path.stat().st_size,sha256=digest(path),
                expanded=sum(f.stat().st_size for f in files),files=names)


def main():
    ap = argparse.ArgumentParser()
    mode = ap.add_mutually_exclusive_group()
    mode.add_argument("--prepare",action="store_true")
    mode.add_argument("--finish",action="store_true")
    ap.add_argument("--previous",type=Path,help="Previous signed version.json from an earlier build")
    args=ap.parse_args()
    ASSETS.mkdir(parents=True,exist_ok=True)
    WORK.mkdir(parents=True,exist_ok=True)
    partial = WORK/"static.zip"
    if not args.finish:
        with zipfile.ZipFile(partial,"w") as z:
            groups = [pack(k,z) for k in STATIC]
        (WORK/"static.json").write_text(json.dumps(groups),encoding="utf8")
        if args.prepare:
            return
    groups = json.loads((WORK/"static.json").read_text(encoding="utf8"))
    check_static_archive(partial, groups)
    temp=WORK/"final.zip"
    shutil.copyfile(partial,temp)
    with zipfile.ZipFile(temp,"a") as z:
        groups.extend(pack(k,z) for k in CORE)
        for part in groups:
            path=ASSETS / ("LiveTranslator-"+part["id"]+"-"+VERSION+".zip")
            if digest(path)!=part["sha256"]:
                raise ValueError("Invalid module "+part["id"])
        if args.previous:
            prev=json.loads(args.previous.read_text(encoding="utf8"))
            if prev["version"]==VERSION:
                raise ValueError("Use an older signed manifest")
            subprocess.run(["pwsh","-NoProfile","-File",str(ROOT/"build/sign.ps1"),"-Verify",str(args.previous)],check=True)
            for part in groups:
                match=next((old for old in prev["parts"] if part["id"]==old["id"] and
                            part["sha256"]==old["sha256"]),None)
                if match:
                    part["version"]=match["version"]
        notes=(ROOT/"build/release-notes.txt").read_text(encoding="utf8").strip()
        manifest=dict(schema=1,product="LiveTranslator-win-x64",version=VERSION,notes=notes,parts=groups)
        (ASSETS/"manifest.json").write_text(json.dumps(manifest,ensure_ascii=False,separators=(",",":")),encoding="utf8")
        subprocess.run(["pwsh","-NoProfile","-File",str(ROOT/"build/sign.ps1"),"-Folder",str(ASSETS)],check=True)
        for ext in ("json","sig"):
            name="version."+ext
            shutil.copyfile(ASSETS/("manifest."+ext),APP/name)
            put(z,APP/name,APP.name+"/"+name)
        z.mkdir(APP.name+"/Models/")
    with zipfile.ZipFile(temp) as z:
        for name in ["LiveTranslator.exe","Engine/worker.pyc","Engine/translation.pyc","Runtime/python.exe",
                     "Updater.exe","Updater.dll","version.json","version.sig","Models/",
                     "Backend/llama-server.exe","Backend/llama-server-impl.dll","Backend/ggml-cuda.dll",
                     "Runtime/Lib/site-packages/nvidia/cublas/bin/cublas64_12.dll",
                     "Runtime/Lib/site-packages/nvidia/cublas/bin/cublasLt64_12.dll"]:
            z.getinfo(APP.name+"/"+name)
        if len(z.namelist())!=len(set(z.namelist())) or z.testzip():
            raise ValueError("Invalid portable ZIP")
        print("CRC OK",len(z.filelist),flush=True)
    temp.replace(FULL)
    sha=digest(FULL)
    FULL.with_suffix(".zip.sha256").write_text(f"{sha}  {FULL.name}\n",encoding="ascii")
    print(FULL.name,FULL.stat().st_size,sha)
    # 1.3.0 is the initial baseline. Later releases include each changed module in the offline bundle.
    offline=APP.parent/f"LiveTranslator-Update-{VERSION}.zip"
    with zipfile.ZipFile(offline,"w",zipfile.ZIP_STORED) as z:
        for name in ("manifest.json","manifest.sig"):
            z.write(ASSETS/name,name,compress_type=zipfile.ZIP_DEFLATED)
        for part in groups:
            if part["version"]==VERSION and (args.previous or VERSION!="1.3.0" or part["id"] in {"App","Engine","Updater"}):
                name=f"LiveTranslator-{part['id']}-{VERSION}.zip"
                z.write(ASSETS/name,name)
    with zipfile.ZipFile(offline) as z:
        if z.testzip():
            raise ValueError("Invalid offline update")
    print(offline.name,offline.stat().st_size,digest(offline))


if __name__=="__main__":
    main()
