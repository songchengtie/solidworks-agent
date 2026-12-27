"""Read-only result summary. Native implementation shared with 看结果.cmd."""
import sys

from companion import launch


def main():
    return launch("show", sys.argv)


if __name__ == "__main__":
    raise SystemExit(main())
