"""Summarize only completed SW jobs with positive handle termination and independently checked writes."""
from __future__ import annotations
import argparse
import hashlib
import json
from pathlib import Path


import sys
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from companion import read_json


def require(ok, message):
    if not ok:
        raise ValueError(message)


def fingerprint(data):
    raw = json.dumps(data, ensure_ascii=False, separators=(',', ':'), sort_keys=True)
    return hashlib.sha256(raw.encode('utf-8')).hexdigest()


def phase(folder, engine, failure=None, *, detailed=False):
    return read_json("record", payload=dict(op="phase", folder=str(folder.resolve()),
                                           engine=engine, failure=failure, detailed=detailed))


def audit(job, rehash=False, *, compare=False):
    return read_json("record", payload=dict(op="audit", job=job, rehash=rehash, compare=compare))


def summarize(rows):
    return read_json("record", payload=dict(op="summary", rows=rows)) if rows else {}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('jobs', nargs='+')
    parser.add_argument('--rehash', action='store_true')
    parser.add_argument('--compare', action='store_true')
    parser.add_argument('--out', type=Path)
    args = parser.parse_args()
    rows = [audit(job, args.rehash, compare=args.compare) for job in args.jobs]
    data = dict(runs=rows, matched=summarize(rows) if args.compare else {})
    if args.out:
        args.out.write_text(json.dumps(data, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(json.dumps(data['matched'] or [{'job': row['job'], 'counts': row['counts']} for row in rows],
                     ensure_ascii=False))


if __name__ == '__main__':
    main()
