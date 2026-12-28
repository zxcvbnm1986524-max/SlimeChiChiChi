"""Release checks for SlimeChiChiChi.

This performs real working-set trimming, then writes JSON evidence under
tests/results. It also renders the GUI through its own --render mode.
"""
from __future__ import annotations

import json
import os
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
_executables = sorted((ROOT / "dist").glob("*.exe"))
EXE = _executables[0] if _executables else ROOT / "dist" / "missing.exe"
RESULTS = ROOT / "tests" / "results"
ASSETS = ROOT / "assets"


def run(args: list[str], timeout: int = 30) -> int:
    print("$ " + EXE.name + " " + " ".join(args), flush=True)
    completed = subprocess.run([str(EXE), *args], timeout=timeout)
    print(f"  exit={completed.returncode}", flush=True)
    return completed.returncode


def main() -> int:
    if not EXE.is_file():
        print(f"Missing {EXE}; run build.ps1 first.", file=sys.stderr)
        return 1
    RESULTS.mkdir(parents=True, exist_ok=True)
    ASSETS.mkdir(parents=True, exist_ok=True)

    snapshot = RESULTS / "memory-snapshot.json"
    assert run(["--snapshot", "--report", str(snapshot)]) == 0
    snap = json.loads(snapshot.read_text(encoding="utf-8"))
    assert snap["totalPhysicalBytes"] > 0
    print(f"  total={snap['totalPhysicalBytes'] / 2**30:.2f} GiB,"
          f" used={snap['usedPercent']:.1f}%", flush=True)

    assert run(["--render", str(ASSETS / "preview.png")]) == 0
    assert run(["--render", str(ASSETS / "preview-after-optimize.png"),
                "--render-after-optimize"]) == 0
    assert run(["--render", str(RESULTS / "preview-second-run.png"),
                "--render-after-optimize"]) == 0

    history = ROOT / "dist" / "data" / "history.tsv"
    lines = history.read_text(encoding="utf-8").splitlines() if history.exists() else []
    assert len(lines) >= 2, f"Expected persisted UI history, got {len(lines)} line(s)"
    print(f"  persisted history entries: {len(lines)}", flush=True)

    light_report = RESULTS / "optimize-light.json"
    assert run(["--optimize", "--report", str(light_report)], timeout=40) == 0
    light = json.loads(light_report.read_text(encoding="utf-8"))
    assert light["success"] and light["mode"] == "trim"
    assert light["trimmedProcessCount"] > 0
    assert light["trimmedWorkingSetBytes"] > 0
    print(f"  trimmed {light['trimmedProcessCount']} processes,"
          f" working set -{light['trimmedWorkingSetBytes'] / 2**20:.1f} MiB,"
          f" available {light['availableDeltaBytes'] / 2**20:+.1f} MiB,"
          f" {light['seconds']:.2f}s", flush=True)

    deep_report = RESULTS / "optimize-deep-nonadmin.json"
    deep_rc = run(["--optimize", "--deep", "--report", str(deep_report)])
    deep = json.loads(deep_report.read_text(encoding="utf-8"))
    assert deep_rc == 1 and not deep["success"] and deep["mode"] == "deep"
    assert "管理员权限" in deep["error"]
    print(f"  deep mode without elevation correctly refused: {deep['error']}", flush=True)

    print("SMOKE CHECKS PASSED", flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
