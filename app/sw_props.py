"""Compatibility launcher for swjob.cmd props."""
import sys
from companion import launch


def main(argv):
    return launch("props", argv)


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
