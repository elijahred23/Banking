#!/usr/bin/env python3
"""Force-stop running applications from this Banking checkout."""

from __future__ import annotations

import argparse
import os
from pathlib import Path
import sys
import time

sys.dont_write_bytecode = True
from run_all import ROOT, find_projects

try:
    import psutil
except ImportError:
    python = ROOT / ".venv" / ("Scripts/python.exe" if os.name == "nt" else "bin/python")
    if python.is_file() and Path(sys.prefix) != ROOT / ".venv":
        os.execv(str(python), [str(python), *sys.argv])
    sys.exit("Missing psutil. See the stop_all.py setup instructions in README.md.")


def target(process: psutil.Process, projects: dict[str, Path]) -> str | None:
    exe = Path(process.exe())
    name = exe.stem if exe.suffix.lower() == ".exe" else exe.name
    if name in projects and projects[name].parent / "bin" in exe.parents:
        return name

    if name != "dotnet" and not name.lower().startswith("python"):
        return None
    args = process.cmdline()[1:]
    if not args:
        return None

    def resolve(value: str) -> Path:
        path = Path(value)
        return path.resolve() if path.is_absolute() else (Path(process.cwd()) / path).resolve()

    if name != "dotnet":
        if Path(args[0]).name == "run_all.py" and resolve(args[0]) == ROOT / "run_all.py":
            return "run_all.py"
        return None

    if args[0] in ("run", "watch"):
        location = "."
        for index, arg in enumerate(args[1:], 1):
            if arg == "--":
                break
            if arg in ("--project", "-p") and index + 1 < len(args):
                location = args[index + 1]
                break
            if arg.startswith("--project="):
                location = arg.split("=", 1)[1]
                break
        path = resolve(location)
        for project in projects.values():
            if path in (project, project.parent):
                return project.stem
    else:
        app = args[1] if args[0] == "exec" and len(args) > 1 else args[0]
        dll = Path(app)
        if dll.suffix == ".dll" and dll.stem in projects:
            if projects[dll.stem].parent / "bin" in resolve(app).parents:
                return dll.stem
    return None


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dry-run", action="store_true", help="List matches without stopping them")
    args = parser.parse_args()
    projects = {p.stem: p for p in find_projects()}
    deadline = time.monotonic() + 5
    stopped = set()
    while True:
        matches = []
        psutil.process_iter.cache_clear()
        for proc in psutil.process_iter():
            try:
                label = target(proc, projects)
                if label and proc.status() != psutil.STATUS_ZOMBIE:
                    matches.append((label, proc))
            except (psutil.NoSuchProcess, psutil.AccessDenied, OSError):
                continue
        if not matches:
            print(f"Stopped {len(stopped)} processes." if stopped else "No accessible Banking processes found.")
            return 0
        if time.monotonic() >= deadline and not args.dry_run:
            print("Still running:", [(label, p.pid) for label, p in matches], file=sys.stderr)
            return 1
        # Stop the launcher first, then rescan for children started during shutdown.
        for label, proc in sorted(matches, key=lambda item: item[0] != "run_all.py"):
            try:
                if proc not in stopped:
                    print(f"{label} (PID {proc.pid})")
                    if not args.dry_run:
                        proc.kill()
                        stopped.add(proc)
            except psutil.NoSuchProcess:
                pass
            except psutil.AccessDenied:
                print(f"Permission denied for PID {proc.pid}", file=sys.stderr)
                return 1
        if args.dry_run:
            return 0
        time.sleep(0.15)


if __name__ == "__main__":
    raise SystemExit(main())
