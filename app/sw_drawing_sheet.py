"""Compatibility launcher for swjob.cmd sheet."""
import sys
from companion import launch


def main(argv):
    return launch("sheet", argv)


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
