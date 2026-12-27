"""Compatibility entry points for the native command and report tools."""
from __future__ import annotations

import json
from pathlib import Path
import subprocess

EXE = Path(__file__).resolve().parent / "bin" / "SwJob.Tools.exe"


def launch(command, argv):
    args = list(argv[1:])
    if command != "show" and args and args[0].lower().replace("_", "-") == command:
        args.pop(0)
    return subprocess.run([str(EXE), command, *args], check=False).returncode


def read_json(command, *args, payload=None, exe=EXE):
    data = None if payload is None else json.dumps(payload, ensure_ascii=False, allow_nan=False).encode()
    proc = subprocess.run([str(exe), command, *map(str, args)], input=data,
                          capture_output=True, check=False)
    if not proc.stdout:
        raise RuntimeError(proc.stderr.decode("utf-8", errors="replace")[-500:] or "No tool output")
    response = json.loads(proc.stdout)
    if proc.returncode:
        raise ValueError(response["error"]["message"])
    return response
