"""Check that the explicit development profile changes only the intended plan flags."""
from __future__ import annotations
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from swplan import Job


def main() -> None:
    with tempfile.TemporaryDirectory(prefix="swjob-profile-") as folder:
        root = Path(folder)
        source = root / "source"
        source.mkdir()
        for name in ("装配.SLDASM", "垫.SLDPRT", "螺钉.SLDPRT"):
            (source / name).write_bytes(name.encode())

        def digest(name: str) -> str:
            return hashlib.sha256((source / name).read_bytes()).hexdigest()

        step = Job("profile", source, engine="direct").pattern(
            "装配.SLDASM", "默认", sha256=digest("装配.SLDASM"),
            origin="profile-test", seed="轴-1", linear="线性", mirror="镜向",
            count=3, spacing_mm=10, trial_mm=10.1,
            carrier_sha256=digest("垫.SLDPRT"), shaft_sha256=digest("螺钉.SLDPRT"),
            fit=dict(carrier="垫.SLDPRT", shaft="螺钉.SLDPRT", bore_mm=3.2,
                     shaft_mm=3, expected=6, seat_radius_mm=2),
        ).data["steps"][0]
        step["action"] = "replay"
        plan = root / "plan.json"
        plan.write_text(json.dumps({"schema": 1, "units": "mm-deg", "id": "profile-test",
                                    "engine": "direct", "source": str(source), "steps": [step]},
                                   ensure_ascii=False), encoding="utf-8")
        exe = ROOT / "bin" / "swjob.exe"
        env = os.environ.copy()
        env["SWJOB_OFFLINE_ONLY"] = "1"
        for profile, expected in (("production", True), ("dev-fast", False)):
            env["SWJOB_PROFILE"] = profile
            result = subprocess.run([str(exe), "plan", str(plan), "--json"],
                                    env=env, capture_output=True)
            if result.returncode:
                raise AssertionError((profile, result.returncode,
                                      result.stdout.decode("utf-8", "replace"),
                                      result.stderr.decode("utf-8", "replace")))
            data = json.loads(result.stdout.decode("utf-8-sig"))
            assert data["profile"] == profile, data
            assert data["cold_reopen"] is expected, data
        print(json.dumps({"passed": 2, "checks": ["production_cold_reopen", "dev_fast_skips_cold_reopen"]},
                         ensure_ascii=False))


if __name__ == "__main__":
    main()
