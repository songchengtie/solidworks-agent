"""Resolve a top-level rotational test from an actual mate. Return evidence only for the same inputs."""

import math

import snapshot as snap
from snapshot import encode, ensure, sha


def rotation(db, job, component, axis_mate, degrees=5.0, result_job=""):
    from swplan import Job

    ensure(math.isfinite(degrees) and 0.01 <= degrees < 180, "输入正的试转幅值，范围 0.01 ≤ 角度 < 180")
    row = db.execute("SELECT state_sha FROM meta WHERE job=?", (job,)).fetchone()
    ensure(row, "未收录此任务")
    trace, _, meta, inputs = snap.verified_trace(job, row[0])
    ensure(trace["rebuilt"] and trace["file"].lower().endswith(".sldasm"), "需要重建成功的装配")
    candidates = [
        i for i in trace["context"]["instances"] if i["name"] == component and not i.get("parent")
    ]
    ensure(
        len(candidates) == 1
        and candidates[0].get("fixed_position") is False
        and candidates[0].get("constraint_status") == 2,
        "需要明确的顶层、未固定、欠约束实例",
    )
    mates = [
        m
        for m in trace["context"]["mates"]
        if m["name"] == axis_mate and m["file"] == trace["file"] and m["config"] == trace["config"]
    ]
    ensure(len(mates) == 1, "无法定位唯一根装配配合")
    mate = mates[0]
    ends = mate.get("entities") or []
    ensure(
        mate["kind"] == "concentric"
        and mate.get("suppressed") is False
        and mate.get("error") == 0
        and mate.get("lock_rotation") is False
        and len(ends) == 2
        and sum(e.get("component") == component for e in ends) == 1
        and all(e.get("surface") == "cylinder" or e.get("curve") == "circle" for e in ends),
        "只能试已确认未锁转、无错误且直接引用该实例的同心配合",
    )
    cases = [
        {"name": name, "component": component, "axis_mate": axis_mate, "angle_deg": sign * float(degrees)}
        for name, sign in [("正转", 1), ("反转", -1)]
    ]
    tag = "turn-" + sha(encode([job, meta["trace_sha"], cases]).encode())[:18]
    plan = Job(tag, meta["source"]).turn(trace["file"], trace["config"], cases=cases)
    out = {
        "scope": "已重核原采集记录、输入和工位",
        "job": job,
        "manifest": plan.data,
        "executed": False,
        "limits": "只检验指定角度的装配求解。运动意图、行程、碰撞、齿面接触和草图验收另核。",
    }
    if not result_job:
        return out
    ensure(result_job == tag, "试转任务号与输入、配合或角度不匹配")
    st, d, h = snap.state(result_job)
    ensure(
        st["session"]["exit"] == "clean" and snap.load(st, d, "request.json") == plan.data,
        "试转清单或退出状态不一致",
    )
    ensure(st["runtime"]["core"] == meta["core"] and st["runtime"]["sw"] == meta["sw"], "执行版本变化")
    ensure(
        snap.load(st, d, "input.json") == inputs == snap.load(st, d, "output.json"),
        "试转输入内容或依赖有变化",
    )
    snap.validate(result_job, len(inputs))
    result = snap.load(st, d, "turn-1.json")
    ensure((result["file"], result["config"]) == (trace["file"], trace["config"]), "试转根文档或配置不符")
    observed = [c["summary"] for c in result["cases"]]
    ensure(
        len(observed) == 2
        and all(
            r["driver"] == component
            and r["axis_mate"] == axis_mate
            and r["requested_deg"] == c["angle_deg"]
            and r["restored"]
            for c, r in zip(cases, observed)
        ),
        "试转记录不完整或未还原",
    )
    ensure(h == snap.state(result_job)[2], "试转任务已变化")
    return dict(
        out,
        executed=True,
        result_job=result_job,
        cases=observed,
        both_reached=all(r["reached"] and r["rebuilt"] and not r["errors"] for r in observed),
    )
