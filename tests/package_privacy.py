"""Exercise the pip install, runtime reuse and final ZIP paths without a network or signing key."""
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "build"))
import package
import prepare


class PackagingPrivacy(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.app = self.root / "LiveTranslator-1.3.2"
        self.runtime = self.app / "Runtime"

    @staticmethod
    def populate(site):
        for name in ["bin/cli.exe", "bin/cli-script.py", ".cuda-cache/cache.bin", "nvidia/cublas/bin/cublas64_12.dll",
                     "nvidia/cudnn/bin/cudnn64_9.dll", "example/__init__.py"]:
            path = site / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"sample")

    def check_site(self):
        site = self.runtime / "Lib/site-packages"
        self.assertFalse((site / "bin").exists())
        self.assertFalse((site / ".cuda-cache").exists())
        for name in ["nvidia/cublas/bin/cublas64_12.dll", "nvidia/cudnn/bin/cudnn64_9.dll", "example/__init__.py"]:
            self.assertTrue((site / name).is_file())

    def test_install(self):
        def install(cmd, check):
            self.populate(Path(cmd[cmd.index("--target") + 1]))
        with patch.multiple(prepare, TOOLS=self.root, RUNTIME=self.runtime), \
                patch.object(prepare.subprocess, "run", side_effect=install):
            prepare.pip("example")
        self.check_site()

    def test_reuse(self):
        old = self.root / "LiveTranslator-1.3.1"
        self.populate(old / "Runtime/Lib/site-packages")
        (old / "Runtime/python.exe").touch()
        (old / "Backend").mkdir()
        (old / "Backend/llama-server.exe").touch()
        with patch.multiple(prepare, OUT=self.app, RUNTIME=self.runtime):
            prepare.reuse()
        self.check_site()
        self.assertTrue((old / "Runtime/Lib/site-packages/bin/cli.exe").exists())

    def test_existing_runtime(self):
        self.populate(self.runtime / "Lib/site-packages")
        full = self.root / "full.zip"
        with patch.multiple(package, APP=self.app, ASSETS=self.root), zipfile.ZipFile(full, "w") as z:
            part = package.pack("Runtime", z)
        package.check_static_archive(full, [part])
        with zipfile.ZipFile(self.root / f"LiveTranslator-Runtime-{package.VERSION}.zip") as z:
            self.assertEqual(z.namelist(), part["files"])
        self.assertEqual(len(part["files"]), 3)
        self.assertIn("Runtime/Lib/site-packages/nvidia/cudnn/bin/cudnn64_9.dll", part["files"])
        stale = "Runtime/Lib/site-packages/BIN/cli.exe"
        with self.assertRaises(ValueError):
            package.check_static_archive(full, [{"files": [stale]}])
        with zipfile.ZipFile(full, "a") as z:
            z.writestr(self.app.name + "/" + stale, b"stale")
        with self.assertRaises(ValueError):
            package.check_static_archive(full, [part])


if __name__ == "__main__":
    unittest.main()
