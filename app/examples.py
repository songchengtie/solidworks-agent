"""A small offline index over the published evidence. This never authorizes a CAD action."""

from pathlib import Path
from typing import Any
import json
from hashlib import sha256

VERSION = "1.0.0"
EVIDENCE_VERSION = "0.5.1"


def ensure(condition, message):
    if not condition:
        raise ValueError(message)


def unjson(raw):
    return json.loads(raw.decode("utf-8-sig"))


def sha(raw):
    return sha256(raw).hexdigest()


HERE = Path(__file__).resolve().parent
STATIC = HERE / "data" / "静态干涉.json"
BASE = HERE / "data" / "发布验收.json"
SUPPLEMENT = HERE / "data" / "隔垫对照.json"
FILTERS = ("all", "silent", "mate", "uncertain", "movement", "increased", "indirect")


def select(data, old, text="", signal="all", limit=5, job=""):
    ensure(signal in FILTERS, "signal 可选 " + "、".join(FILTERS))
    ensure(type(limit) is int and 1 <= limit <= 20, "limit 为 1 到 20")
    terms = text.casefold().split()
    ensure(not job or job in data["cases"], "找不到这个发布样例，先清空 job 或改用本机 result")
    rows = []
    for key, t in data["cases"].items():
        if job and key != job:
            continue
        v = old["variants"][key]
        ensure(
            t["recipe"] == v["learn"]
            and t["targets_mm"] == v["targets_mm"]
            and t["context"] == v["assembly"]["job"]
            and t["assembly_sketch_gate"] == v["assembly"]["sketch_gate"]
            and not t["release_approved"],
            "发布案例与基线或放行状态不符",
        )
        faults = t["new_or_increased"]
        labels = []
        if faults:
            labels.append("increased")
        if any(not f["direct"] for f in faults):
            labels.append("indirect")
        if faults and not t["after_mate_errors"]:
            labels.append("silent")
        if t["new_mate_errors"]:
            labels.append("mate")
        if t["moved"]:
            labels.append("movement")
        if not t["comparison_complete"]:
            labels.append("uncertain")
        if signal != "all" and signal not in labels:
            continue
        words = " ".join(
            [
                key,
                t["sample"],
                t["recipe"],
                t["reference"],
                t["assembly"],
                *t["targets_mm"],
                *t["occurrences"],
                *labels,
                "配合没报错但发生干涉 零配合错误" if "silent" in labels else "",
                "间接干涉 邻件" if "indirect" in labels else "",
                " ".join(x["name"] for x in t["new_mate_errors"]),
                " ".join(name for r in faults for name in r["pair"]),
            ]
        ).casefold()
        if not all(word in words for word in terms):
            continue
        args = " ".join(f"{name}={val:g}" for name, val in sorted(t["targets_mm"].items()))
        rows.append(
            dict(
                job=key,
                sample=t["sample"],
                recipe=t["recipe"],
                targets_mm=t["targets_mm"],
                signals=labels,
                new_mate_errors=[x["name"] for x in t["new_mate_errors"]],
                mate_error_count=len(t["after_mate_errors"]),
                moved=len(t["moved"]),
                sketch_gate=t["assembly_sketch_gate"],
                assembly_sketch_failures=t["assembly_sketch_failures"],
                added_pairs=sum(x["change"] == "added" for x in faults),
                increased_pairs=sum(x["change"] == "increased" for x in faults),
                indirect_pairs=sum(not x["direct"] for x in faults),
                unresolved_pair_count=len(t["uncertain_pairs"]),
                comparison_complete=t["comparison_complete"],
                target_coverage_complete=t["target_coverage_complete"],
                recheck=f".\\swmodel.cmd adapt {t['recipe']} {args} --read --interference",
            )
        )
    rows.sort(
        key=lambda r: ("silent" not in r["signals"], len(r["targets_mm"]), -r["added_pairs"], r["sample"])
    )
    result = dict(
        version=data["version"],
        evidence="archived",
        current_files_checked=False,
        release_approved=False,
        scope="只读发布样本。silent 表示配合零报错仍有交叠增量，可同时含 uncertain，另看 comparison_complete。CLI 用 recheck 行追加 --diagnose，MCP 用 adapt，设置 read、check_interference、diagnose 为 true。复查需原始记录。组件自由度另核，草图必须完全定义。",
        matched=len(rows),
        rows=rows[:limit],
    )
    if job and rows:
        result["evidence_detail"] = data["cases"][job]
    return result


def examples(text: str = "", signal: str = "all", limit: int = 5, job: str = "") -> dict[str, Any]:
    """离线检索发布样例，不能据此交付。signal 可选 all、silent（有交叠增量且没有配合报错）、mate、movement、increased、indirect（邻件）、uncertain。可传 make 号读明细。"""
    raw = BASE.read_bytes()
    batch = STATIC.read_bytes()
    data = unjson(batch)
    ensure(data["version"] == EVIDENCE_VERSION and data["base_report_sha256"] == sha(raw), "基线报告摘要不匹配")
    prior = unjson(raw)
    ensure(SUPPLEMENT.is_file(), "缺少隔垫对照，软件包不完整")
    proof = SUPPLEMENT.read_bytes()
    ensure(
        sha(proof) == "349990c32b4ae6e3540152d404dc044ce777b61e418e3ff5344c1898da0f3470",
        "补充报告摘要不匹配",
    )
    extra = unjson(proof)
    ensure(
        extra["first_report_sha256"] == sha(batch)
        and extra["version"] == data["version"]
        and extra["cases"].keys() == extra["variants"].keys()
        and not (extra["cases"].keys() & data["cases"].keys())
        and not extra["release_approved"],
        "补充对照与首批记录不一致",
    )
    prior["variants"].update(extra["variants"])
    data["cases"].update(extra["cases"])
    data["cases"][extra["primary"]].update(
        controls=extra["controls"], controls_complete=extra["controls_complete"]
    )
    return select(data, prior, text=text, signal=signal, limit=limit, job=job)
