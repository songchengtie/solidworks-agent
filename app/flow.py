"""Compact plan or verification for an AI client. One input = one pinned learned reference."""

import native as n
import variant
import assembly
import diagnosis
from snapshot import ensure


def explain(report):
    observed = diagnosis.signal(report)
    observed.update(
        instances=report["replaced_instances"],
        direct_mates=len(report["related_mates"]),
        moved_count=len(observed["moved"]),
        sketch_scope=report["sketch_scope"],
        sketch_failures_before=report["sketch_failures_before"],
        new_sketch_failures=report["new_sketch_failures"],
        sketch_failures=report["sketch_failures"],
        mobility_review=report["mobility_review"],
        baseline_errors=report["errors_before"],
        moved=observed["moved"][:12],
        measured_rebuild=report["rebuilt"],
        read_issues=report["read_issues"],
    )
    return observed


def summary(record, context, controls=None):
    blocked = context["static_gate"] == "blocked" or context["sketch_gate"] == "blocked"
    evidence = dict(
        id=record["id"],
        recipe=record["learn"],
        requested_mm=record.get("equivalent_request_mm", record["targets_mm"]),
        source=record["reference"]["file"],
        source_job=record["reference"]["job"],
        file=record["file"],
        edits=record["edits"],
        box_mm=record["box_mm"],
        cold_reopen=record["cold_reopen"],
        sketches=record["sketches"],
        reverse_tests=len(record["restored"]),
        assembly=explain(context),
        sketch_scope="此列表仅含保存并冷复开的单个变体。整套装配另看 assembly.sketch_gate。",
        assembly_disposition="blocked" if blocked else "review_required",
        release_approved=False,
        cad_release="not_assessed",
        scope="尺寸以 mm 计。只核软件和静态装配响应，未测干涉、行程、载荷或加工。",
    )
    if controls is not None:
        evidence["controls_complete"] = controls["complete"]
        evidence["controls"] = [
            dict(
                restore=c["restore"],
                back_to_mm=c["back_to_mm"],
                job=c.get("job"),
                cleared_errors=c.get("cleared_errors", []),
                motion_gone=c.get("motion_gone", []),
                remaining_errors=c.get("observed", {}).get("errors", c.get("errors")),
                unverified=c.get("unverified"),
            )
            for c in controls["cases"]
        ]
        evidence["controls_scope"] = controls["scope"]
    if context["impact"] == "new_or_changed_fault":
        evidence["next"] = "停止装配放行。优先复核新增配合错误和偏轴。对照只用于定位，保留原目标。"
    elif context["sketch_gate"] != "observed_3":
        evidence["next"] = "整套装配草图未达到要求。按原任务号查 checks，组件自由度分开看。"
    else:
        evidence["next"] = "核对未测项目、组件运动意图及实物接口，尚未进行交付验收。"
    return evidence


def adapt(recipe, targets, *, read=False, execute=False, diagnose=False, plan_id=None, progress=None):
    from model import predict, result

    ensure(not (read and execute), "不能并用只读和执行")
    ensure(recipe.startswith("learn-"), "请使用 recipes 返回的 learn 号锁定实测参数范围")
    if progress:
        progress("核对参考文件及实测尺寸")
    pre = predict(recipe, targets)
    ensure(plan_id is None or plan_id == pre["id"], "参数与预测任务号不符，未提交")
    src = pre["reference"]
    state, folder, _ = n.snap.state(src["job"])
    trace = n.snap.load(state, folder, "request.json")
    (root,) = [s for s in trace["steps"] if s["op"] == "trace"]
    ensure(
        root["file"].lower().endswith(".sldasm") and root["all_loaded"] and root["mates"],
        "需要有来源装配的参考。单件请用 make",
    )
    if not (read or execute):
        return dict(
            id=pre["id"],
            recipe=recipe,
            source=src["file"],
            assembly=root["file"],
            requested_mm=targets,
            edits=pre["edits"],
            expected=pre["expected"],
            mode="plan",
            diagnose_on_fault_or_motion=diagnose,
            scope="只计算，未启动 SW。执行时生成单件、复开、反向试改并装回独立装配副本。",
        )
    if progress:
        progress("核验单件、冷复开和反向试改 " + pre["id"])
    if execute:
        record = variant.build(recipe, targets, execute=True, plan_id=pre["id"])
    else:
        record = result(pre["id"])
    ensure(
        record["id"] == pre["id"] and record["learn"] == recipe and record["edits"] == pre["edits"],
        "变体与计划不符",
    )
    record = dict(record, equivalent_request_mm=targets)
    if progress:
        progress("比对独立装配、配合和实例位姿")
    context = assembly.check(record, execute=execute, read=read)
    controls = None
    if diagnose and (context["impact"] == "new_or_changed_fault" or diagnosis.signal(context)["moved"]):
        # Attribute a change in terms of this request's actual fields, even for equivalent job ids.
        controls = diagnosis.examine(
            dict(record, targets_mm=targets),
            read=read,
            execute=execute,
            observed=context,
            progress=progress,
        )
    return dict(summary(record, context, controls), mode="execute" if execute else "read")
