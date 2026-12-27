"""Compatibility launcher for swjob.cmd fab-pack."""
import sys
from companion import launch


def main(argv):
    return launch("fab-pack", argv)


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
