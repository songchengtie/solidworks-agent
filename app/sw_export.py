"""Compatibility launcher for swjob.cmd export."""
import sys
from companion import launch


def main(argv):
    return launch("export", argv)


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
