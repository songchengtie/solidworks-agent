"""Read-only static SW interference on the identical source and placement of a verified variant."""

import math
from collections import Counter
import sys
from pathlib import Path
from typing import Any

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import native as n
import model
import assembly
from snapshot import ensure
from swplan import Job, query

from examples import VERSION

EXE = HERE / "bin" / "swjob.exe"
CORE = HERE / "bin" / "SwJob.Core.dll"
FLAGS = [False, False, True, False, True, False, False]


def plan(tag, meta):
    key = (
        "clash-"
        + n.fingerprint([VERSION, tag, meta["trace_sha"], meta["manifest"], n.sha(CORE.read_bytes())])[:20]
    )
    return Job(key, meta["source"]).step("clash", file=meta["root"], config=meta["root_config"])


def check_positions(trace, actual):
    before = trace["context"]["instances"]
    expected = {x["name"]: x for x in before}
    observed = {x["name"]: x for x in actual}
    ensure(
        len(before) == len(expected) == len(actual) == len(observed) > 0
        and expected.keys() == observed.keys(),
        "干涉检查的实例清单与装配采集不符",
    )
    skipped = []
    for key, row in expected.items():
        now = observed[key]
        ensure(
            all(now.get(k) == row.get(k) for k in ("file", "config", "suppression")),
            "实例引用或配置变化 " + key,
        )
        if not (now.get("pose") and row.get("pose")):
            skipped.append(key)
            continue
        a, b = now["pose"], row["pose"]
        ensure(
            len(a) == len(b) == 12 and math.dist(a[:9], b[:9]) <= 1e-6 and math.dist(a[9:], b[9:]) <= 1e-4,
            "两次打开姿态不一致，无法归因 " + key,
        )
    return skipped


def read_job(job, meta, trace, inputs):
    key = job.data["id"]
    try:
        st, d, _ = n.snap.state(key)
    except FileNotFoundError as exc:
        raise ValueError(key + " 还没有干涉记录。需要在原工作站显式执行静态检查。") from exc
    except ValueError as exc:
        path = n.snap.HOME / "jobs" / key / "state.json"
        state = n.unjson(path.read_bytes())
        status = state.get("state")
        if status in ("preparing", "queued", "starting", "running", "closing", "exiting"):
            raise ValueError(f"{key} 正在处理（{status}），未读取中间结果。待正常退出后再查。") from exc
        raise
    ensure(
        st["session"]["exit"] == "clean"
        and st["session"]["options_before"] == st["session"]["options_after"]
        and st["session"]["addin"]["before"]
        == st["session"]["addin"]["restored"]
        == st["session"]["addin"]["after_exit"]
        and st["session"]["doc_count"] == 0
        and st["session"]["frame_restored"]
        and st["session"]["cwd_restored"]
        and st["runtime"]["sw"] == meta["sw"]
        and st["runtime"]["core"] == n.sha(CORE.read_bytes())
        and st["runtime"]["cli"] == n.sha(EXE.read_bytes()),
        "原生版本、设置恢复或退出记录不一致",
    )
    status = query(key, "steps", current=True, rehash=True, exe=EXE)
    ensure(
        status["exit_code"] == 0
        and not status.get("unsealed_records")
        and status["checked_inputs"] == status["checked_files"] == len(inputs),
        status.get("error", "工位校验未通过"),
    )
    ensure(
        n.snap.load(st, d, "request.json") == job.data
        and n.snap.load(st, d, "input.json") == inputs == n.snap.load(st, d, "output.json"),
        "输入文件或任务范围不一致",
    )
    result = n.snap.load(st, d, "clash-1.json")
    ensure(
        result["file"] == meta["root"]
        and result["config"] == meta["root_config"]
        and result["flags"] == FLAGS
        and result["restored"] is True
        and result["saved"] is False
        and result["count"] == len(result["hits"]),
        "干涉范围、选项、文件或条数不符",
    )
    result["unmeasured_instances"] = check_positions(trace, result["components"])
    return result


def run(tag, execute=False, read=False):
    trace, _, meta, inputs = n.snap.verified_trace(tag)
    ensure(meta["root"].lower().endswith(".sldasm"), "需要整套装配")
    job = plan(tag, meta)
    key = job.data["id"]
    if execute:
        path = n.HOME / "clashes" / (key + ".json")
        pre = job.submit(path, exe=EXE)
        ensure(
            not pre["exit_code"]
            and not pre["cold_reopen"]
            and pre["planned_writes"] == []
            and pre["steps"] == ["clash"],
            pre.get("error", "必须是单步只读检查"),
        )
        st = job.submit(path, execute=True, exe=EXE)
        ensure(
            st["exit_code"] == 0 and st["state"] == "succeeded" and st["hash"] == pre["sha256"],
            dict(job=key, error=st.get("error")),
        )
    if not (read or execute):
        return key, None
    return key, read_job(job, meta, trace, inputs)


def validated_hits(report):
    names = {r["name"] for r in report["components"]}
    ensure(
        len(names) == len(report["components"])
        and len(names) > 0
        and report["count"] == len(report["hits"]),
        "干涉清单为空、重复或条数不符",
    )
    pairs = {}
    unknown = []
    for row in report["hits"]:
        ids = tuple(sorted(row["names"]))
        ensure(set(ids) <= names, "交叠组件不在已核清单内")
        volume = row.get("body_mm3")
        stated = row.get("reported")
        reasons = []
        if len(ids) == 2 and ids[0] == ids[1]:
            reasons.append("same_instance_multiple_bodies")
        elif len(set(ids)) != 2 or len(ids) != 2:
            reasons.append("pair_unresolved")
        if row.get("possible") is not False or row.get("ignored") is not False:
            reasons.append("possible_or_ignored")
        if not all(type(v) in (int, float) and math.isfinite(v) and v > 0 for v in (volume, stated)):
            reasons.append("missing_or_invalid_volume")
        elif not math.isclose(volume, stated * 1e9, rel_tol=1e-6, abs_tol=1e-6):
            reasons.append("volume_disagreement")
        if reasons:
            problem = dict(row, reasons=reasons)
            for k in ("body_mm3", "reported"):
                if type(problem.get(k)) is float and not math.isfinite(problem[k]):
                    problem[k] = None
            if type(stated) in (int, float) and math.isfinite(stated * 1e9):
                problem["reported_mm3"] = stated * 1e9
            unknown.append(problem)
            continue
        pairs[ids] = pairs.get(ids, 0) + volume
    return pairs, unknown


def compare(before, after, targets):
    ensure(
        before["file"] == after["file"] and before["config"] == after["config"],
        "两次干涉检测根装配或配置不同",
    )
    for doc in (before, after):
        ensure(set(targets) <= {x["name"] for x in doc["components"]} and targets, "目标实例不在已核清单内")
    a, u = validated_hits(before)
    b, v = validated_hits(after)
    u_pairs = {tuple(sorted(row["names"])) for row in u if len(row["names"]) == 2}
    v_pairs = {tuple(sorted(row["names"])) for row in v if len(row["names"]) == 2}
    uncertain = u_pairs | v_pairs

    def unconfirmed(rows):
        return {
            tuple(sorted(x["names"])) for x in rows if len(x["names"]) == 2 and len(set(x["names"])) == 2
        }

    new_reports = unconfirmed(v) - unconfirmed(u) - a.keys()
    skipped = sorted(set(before["unmeasured_instances"] + after["unmeasured_instances"]))
    builds = [before["rebuilt"], after["rebuilt"]]
    complete = all(builds) and not (u or v or skipped)
    findings = []
    for pair in sorted(a.keys() | b.keys() | uncertain):
        old = a.get(pair, 0)
        new = b.get(pair, 0)
        if pair in uncertain or not all(builds) or set(pair) & set(skipped):
            change = "unknown"
        elif not old:
            change = "added"
        elif not new:
            change = "removed"
        elif math.isclose(old, new, rel_tol=1e-7, abs_tol=1e-5):
            change = "retained"
        else:
            change = "increased" if new > old else "decreased"
        findings.append(
            dict(
                pair=list(pair),
                before_mm3=round(old, 8) if change != "unknown" else None,
                after_mm3=round(new, 8) if change != "unknown" else None,
                delta_mm3=round(new - old, 8) if change != "unknown" else None,
                change=change,
                direct=bool(set(pair) & set(targets)),
            )
        )
    related = [r for r in findings if r["direct"]]
    changed = [r for r in findings if r["change"] != "retained"]
    new_faults = [r for r in changed if r["change"] in ("added", "increased")]
    status = (
        "overlap_observed" if b and after["rebuilt"] else ("none_observed" if complete else "unverified")
    )
    return dict(
        static_interference=status,
        reported_counts=[before["count"], after["count"]],
        verified_pairs=[len(a.keys() - u_pairs), len(b.keys() - v_pairs)],
        uncertain_pairs=[list(k) for k in sorted(uncertain)],
        new_reports_unconfirmed=[list(k) for k in sorted(new_reports)],
        target_coverage_complete=all(builds)
        and not (set(targets) & set(skipped))
        and all(x["names"] and not (set(x["names"]) & set(targets)) for x in u + v),
        unresolved_before=u,
        unresolved_after=v,
        unmeasured_instances=skipped,
        rebuilt=builds,
        comparison_complete=complete,
        target_pairs=related,
        changed_pairs=changed,
        new_or_increased=new_faults,
        retained_count=sum(x["change"] == "retained" for x in findings),
        all_pairs=findings,
        release_approved=False,
        cad_release="not_assessed",
        scope="仅当前配置与姿态，包含隐藏实体，不把重合面计入。比较原生干涉体积与交叠实体体积。非零交叠需核意图、过盈及柔性材料。未测行程。",
    )


def compact(data):
    """Bound normal responses. 'detail' preserves every native witness and both raw values."""
    data.pop("all_pairs", None)
    for key in ("unresolved_before", "unresolved_after"):
        if key not in data:
            continue
        rows = data[key]
        counts = Counter((tuple(sorted(x["names"])), tuple(x["reasons"])) for x in rows)
        data[key + "_count"] = len(rows)
        data[key + "_groups"] = [
            dict(names=list(p), reasons=list(reasons), count=n)
            for (p, reasons), n in sorted(counts.items())
        ]
        data[key] = rows[:3]
    return data


def effects(main, control):
    """Compare only proven pairs. Never infer absence from an unresolved record for the same pair."""
    complete = main["comparison_complete"] and control["comparison_complete"]
    if not complete:
        ensure(
            main["new_or_increased"]
            and all(main["rebuilt"] + control["rebuilt"])
            and not (main["unmeasured_instances"] or control["unmeasured_instances"]),
            "主组或对照组重建、位姿或交叠证据不完整",
        )
        for t in (main, control):
            for k in ("unresolved_before", "unresolved_after"):
                groups = t.get(k + "_groups", t[k])
                ensure(all(len(x["names"]) == 2 for x in groups), "无法将未核实记录定位到组件对")
    unknown_main = {tuple(x) for x in main["uncertain_pairs"]}
    added = {tuple(x["pair"]): x for x in main["new_or_increased"]}
    states = {tuple(x["pair"]): x for x in control["all_pairs"]}
    still = {tuple(x["pair"]) for x in control["new_or_increased"]}
    cleared = []
    missing = []
    for pair, row in added.items():
        trial = states.get(pair)
        if trial and trial["change"] == "unknown":
            missing.append(list(pair))
            continue
        ensure((trial["before_mm3"] if trial else 0) == row["before_mm3"], "对照原始交叠体积不一致")
        if pair not in still:
            cleared.append(
                dict(
                    pair=list(pair),
                    before_mm3=row["before_mm3"],
                    requested_mm3=row["after_mm3"],
                    control_mm3=trial["after_mm3"] if trial else 0,
                )
            )
    return dict(
        no_longer_increased=cleared,
        comparison_complete=complete,
        unverified_effect_pairs=missing,
        measured_effects_complete=not missing,
        still_added_or_increased_count=len(still & added.keys()),
        introduced_in_control=[list(p) for p in sorted(still - added.keys() - unknown_main)],
    )


def pair_results(source, context, occurrences, *, read=False, execute=False, progress=None):
    ensure(not (read and execute), "只读与执行不能并用")
    results = []
    for index, tag in enumerate((source, context)):
        if progress:
            progress(("核对原始装配 " if index == 0 else "核对试装副本 ") + tag)
        results.append(run(tag, execute=execute, read=read))
    data = dict(
        clash_jobs=[x[0] for x in results], source_job=source, context=context, occurrences=occurrences
    )
    if read or execute:
        data.update(compare(results[0][1], results[1][1], occurrences))
    return data, results[0][1]


def inspect(job, read=False, execute=False, detail=False, progress=None):
    ensure(not (read and execute), "只读与执行不能并用")
    if progress:
        progress("复查原始参考、变体文件和装配试装")
    record = model.result(job)
    context = assembly.check(record, read=True)
    tags = [context["source_job"], context["assembly_job"]]
    data, _ = pair_results(
        *tags, context["replaced_instances"], execute=execute, read=read, progress=progress
    )
    result = dict(
        job=job,
        assembly=context["assembly"],
        new_mate_errors=context["new_mate_errors"],
        assembly_sketch_gate=context["sketch_gate"],
        assembly_sketch_failures=context["sketch_failures"],
        mode="execute" if execute else "read" if read else "plan",
    )
    if not detail:
        compact(data)
    result.update(data)
    return result


def interference(job: str, detail: bool = False) -> dict[str, Any]:
    """比较原始与试装副本。传 make 号，detail=true 含未变组件对及全部疑点，默认每组展示前三条疑点。仅静态检查。"""
    return inspect(job, read=True, detail=detail)
