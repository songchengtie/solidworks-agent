"""Compatibility launcher for swjob.cmd drawing."""
import sys
from companion import launch, read_json


def make(spec: dict) -> dict:
    return read_json("manifest", "drawing", payload=spec)


def main(argv):
    return launch("drawing", argv)


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
