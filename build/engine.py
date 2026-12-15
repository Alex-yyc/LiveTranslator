"""Build the four first-party engine modules with the embedded interpreter's own bytecode version."""
from pathlib import Path
import py_compile
import sys
root = Path(__file__).resolve().parents[1]
out = Path(sys.argv[1]) / "Engine"
out.mkdir(parents=True, exist_ok=True)
if sys.version_info[:2] != (3, 12):
    raise SystemExit("Run using the shipped Python 3.12 interpreter")
for name in ("worker", "inference", "streaming", "translation"):
    py_compile.compile(str(root / "src/Engine" / (name + ".py")), cfile=str(out / (name + ".pyc")),
                       dfile="Engine/" + name + ".py", doraise=True,
                       invalidation_mode=py_compile.PycInvalidationMode.UNCHECKED_HASH)
