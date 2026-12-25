"""Realize changes only on a private, digest-pinned reference. No overwrite or assembly edits."""

from pathlib import Path
import json
import re
import native as n
import mapping as m
from snapshot import ensure, sha
from swplan import Job


def obtain(doc, selected=None, execute=False, readonly=False):
    recipe = doc if doc.startswith("learn-") else None
    if recipe:
        ensure(
            re.fullmatch("learn-[a-f0-9]{20}", recipe) and selected is None and not execute,
            "使用 learn 任务号时请勿附加 --driver 或重新学习",
        )
        card = n.unjson((n.HOME / "recipes" / (recipe + ".json")).read_bytes())
        ensure(card["version"] == n.VERSION and card["job"] == recipe, "参考版本不符")
        doc, selected = card["doc"], card["drivers"]
    src = n.source(doc)
    job = n.probe_job(src, selected, readonly)
    tag = job.data["id"]
    ensure(recipe is None or (tag == recipe and src["sha256"] == card["sha256"]), "参考与当前实测不符")
    if execute:
        n.run(job, [], src["sha256"])
    ensure((n.snap.HOME / "jobs" / tag / "state.json").exists(), "请先执行 learn --execute 建立实测响应")
    probe = n.measured(tag)
    st, folder, _ = n.snap.state(tag)
    ensure(
        n.snap.load(st, folder, "request.json") == job.data
        and probe["source_sha256"] == src["sha256"]
        and probe["initial"]["config"] == src["config"]
        and probe["initial"]["sketches"] == src["sketches"],
        "探测与来源不匹配",
    )
    m.verified_trials(probe, job.data["steps"][0]["trials"])
    if execute:
        from library import register

        register(src, tag, probe)
    return src, tag, probe


def make_id(tag, edits, after):
    return "make-" + n.fingerprint([n.VERSION, tag, edits, after])[:20]


def compile_plan(doc, targets, selected=None, readonly=False):
    src, tag, probe = obtain(doc, selected, readonly=readonly)
    edits, after = m.solve(probe, targets)
    init = probe["initial"]
    before = {k: init[k] for k in ("box", "volume", "bodies", "dimensions", "sketches", "cylinders")}
    key = make_id(tag, edits, after)
    job = Job(key, n.HOME / "inputs" / tag).part(
        src["file"], src["config"], trials=edits, edits=edits, expect=before, after=after
    )
    return src, tag, job


def check_build(step, part, actual):
    ensure(part["commit"] is True and step["set"] == step["trials"], "缺少提交前逐项验证")
    m.verified_trials(part, step["trials"])
    m.verify_dims(part["initial"], actual, step["set"])
    m.same_shape(part["final"], actual)
    ensure(
        all(m.near(a, b) for a, b in zip(m.signatures(actual), m.signatures(step["after"]), strict=True)),
        "复开后几何不符合预测",
    )


def reverse_trials(step):
    return [dict(x, **{"from": x["to"], "to": x["from"]}) for x in step["set"]]


def check_post(step, actual, proof):
    ensure(proof["commit"] is False, "反向检查不能保存")
    m.verified_trials(proof, reverse_trials(step))
    m.same_shape(actual, proof["initial"])


def build(doc, targets, selected=None, execute=False, plan_id=None):
    src, tag, job = compile_plan(doc, targets, selected)
    targets = {k: float(targets[k]) for k in sorted(targets)}
    step = job.data["steps"][0]
    key = job.data["id"]
    ensure(plan_id is None or plan_id == key, "实际执行计划已改变，拒绝提交")
    report = dict(
        version=n.VERSION,
        id=key,
        reference=src,
        learn=tag,
        targets_mm=targets,
        edits=step["set"],
        expected=step["after"],
        executed=False,
        mechanical_audit="not_run",
        cad_release="not_assessed",
    )
    if not execute:
        pre = job.submit(n.HOME / "plans" / (key + ".json"))
        ensure(
            not pre["exit_code"] and pre["cold_reopen"] and pre["planned_writes"] == [src["file"]],
            pre.get("error"),
        )
        return dict(report, plan=pre["plan"])
    state, folder = n.run(job, [src["file"]], src["sha256"])
    part = n.snap.load(state, folder, "part-1.json")
    check = n.cold_check(state, folder)
    out = Path(state["work"]) / src["file"]
    raw = out.read_bytes()
    digest = sha(raw)
    ensure(
        digest == check["hash"] == n.snap.load(state, folder, "output.json")[src["file"]] != src["sha256"]
        and check["file"] == src["file"]
        and part["commit"]
        and part["source_sha256"] == src["sha256"],
        "冷复开文件、工位、来源或摘要不匹配",
    )
    actual = check["actual"]
    ensure(
        actual["config"] == src["config"] and actual["sketches"] == src["sketches"],
        "冷复开配置或草图数量变化",
    )
    check_build(step, part, actual)
    # Verify editability of the saved version itself. Never publish a file on failure.
    stage = n.HOME / "post" / key
    file = key + ".SLDPRT"
    n.write_once(stage / file, raw)
    reverse = reverse_trials(step)
    verify = (
        Job("post-" + key[5:], stage)
        .part(file, src["config"], trials=reverse, expect=step["after"])
        .trace(file, config=src["config"])
    )
    v, d = n.run(verify, [], digest)
    proof = n.measured(verify.data["id"])
    trace = n.snap.load(v, d, "trace-2.json")
    (rec,) = trace["records"]
    ensure(
        rec["configurations"] == [src["config"]]
        and rec["config"] == src["config"]
        and not rec["references"]
        and not rec["issues"]
        and len(rec["sketches"]) == src["sketches"]
        and all(
            s.get("status") == 3 and s.get("fixed") == 0 and s.get("suppressed") is False
            for s in rec["sketches"]
        ),
        "复验配置或草图不符合要求",
    )
    check_post(step, actual, proof)
    ensure(
        sha(Path(src["path"]).read_bytes()) == src["sha256"] and sha((stage / file).read_bytes()) == digest,
        "核验过程中来源或目标变化",
    )
    result = n.HOME / "variants" / key
    response = dict(
        report,
        executed=True,
        post=verify.data["id"],
        sha256=digest,
        file=str(result / file),
        volume_mm3=actual["volume"],
        box_mm=m.extents(actual),
        sketches=actual["sketch_data"],
        restored=[r["delta"] for r in proof["runs"]],
        cold_reopen="verified",
    )
    n.write_once(result / file, raw)
    path = result / "evidence.json"
    if path.exists():
        prior = n.unjson(path.read_bytes())
        ensure(dict(prior, targets_mm=targets) == response, "既有证据不符，拒绝覆盖")
        if prior["targets_mm"] != targets:
            _, _, other = compile_plan(doc, prior["targets_mm"], selected, readonly=True)
            ensure(other.data == job.data, "既有目标无法复现")
            return dict(prior, equivalent_request_mm=targets)
    n.write_once(path, json.dumps(response, ensure_ascii=False, indent=2).encode())
    return response
