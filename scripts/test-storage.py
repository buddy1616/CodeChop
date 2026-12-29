"""Exercise the embedded provider with fake Windows inventory on Linux."""
import json
import os
from pathlib import Path
import subprocess
import sys

if sys.platform != "linux":
    raise SystemExit("Linux simulation only")


def call(action="Inspect", expected=None, case="", fail=False):
    request = dict(drive="F", action=action, expected=expected, roots=["C"], label="TEST")
    run = subprocess.run(["pwsh", "-NoProfile", "-File", Path(__file__).resolve().parents[1] / "tests/StorageMocks.ps1"],
                         input=json.dumps(request) + "\n", capture_output=True, text=True,
                         env=dict(os.environ, CASE=case))
    if bool(run.returncode) != fail:
        raise RuntimeError(run.stdout + run.stderr)
    return run.stdout.strip()


snapshot = call()
assert not json.loads(snapshot)["Protected"]
for reason in ("sibling", "boot", "paging"):
    assert json.loads(call(case=reason))["Protected"]
    assert "protected" in call("ReplacePartition", snapshot, reason, True)
assert "changed" in call("Format", snapshot.replace("abc", "other"), fail=True)
assert call("ReplacePartition", snapshot).splitlines() == ["remove", "create", "format FAT32", "type"]
assert call("Preserve", snapshot) == "relabel"
assert call("Flush", snapshot) == "flush"
print("PASS simulated Windows inventory, protection, identity, replacement, relabel and flush")
