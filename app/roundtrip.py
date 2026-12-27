"""Check an annulus trial against the same rules as sketch-evidence."""

from companion import read_json


def has_round_trip(trial, r, sketch, dims):
    # Ignore unrelated operations before starting the read-only helper.
    if not trial or trial["commit"] or trial["file"] != r["file"] or trial["source_sha256"] != r["sha256"]:
        return None
    if trial["initial"]["config"] != r["config"]:
        return None
    return read_json("record", payload=dict(op="annulus", trial=trial, record=r, sketch=sketch, dimensions=dims))
