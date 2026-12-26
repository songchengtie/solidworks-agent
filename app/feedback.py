"""Proactive Issue & PR feedback helper for SolidWorks Agent.

Zero external dependencies (Python 3.12 stdlib only). Never launches SolidWorks,
never reads CAD geometry, and never submits anything automatically.
"""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import platform
import re
import subprocess
import sys
from typing import Iterable
from urllib.parse import quote

REPO = "songchengtie/solidworks-agent"
REPO_URL = f"https://github.com/{REPO}"
ISSUE_URL = f"{REPO_URL}/issues/new?template=bug.md"
PR_URL = f"{REPO_URL}/compare"
CONTRIBUTING_URL = f"{REPO_URL}/blob/main/CONTRIBUTING.md"
CAD_EXTENSIONS = {
    ".sldprt",
    ".sldasm",
    ".slddrw",
    ".step",
    ".stp",
    ".stl",
    ".dxf",
    ".x_t",
    ".x_b",
}

_SAFE_JOB_ID_RE = re.compile(r"^[A-Za-z0-9._-]{1,64}$")
# Match a whole path, including spaces, up to a clear delimiter. Prefer
# omitting adjacent unquoted prose to exposing a project or model name.
_PATH_START = (
    r"(?<![a-zA-Z0-9_.])[a-zA-Z]:[\\/]|(?<![:/])//|\\\\|"
    r"(?<![\w.:/])/(?=[^/\s\"'<>|]+(?:/|\.))"
)
_PATH_RE = re.compile(
    rf"(?:{_PATH_START})[^\r\n\"<>|\x60]*?"
    rf"(?=[\r\n\"<>|\x60]|\Z|\s+(?:{_PATH_START}|--[a-zA-Z]))"
)
_DOCTOR_SAFE_FIELDS = (
    "version",
    "engine_default",
    "inproc_ready",
    "sw_version",
    "lock_state",
    "interop",
)


def _replace_ci(text: str, needle: str, replacement: str) -> str:
    if not needle:
        return text
    pattern = re.compile(re.escape(needle), re.IGNORECASE)
    return pattern.sub(lambda _: replacement, text)


def _env_replacements() -> list[tuple[str, str]]:
    pairs: list[tuple[str, str]] = []
    candidates = (
        ("SWJOB_HOME", "<SWJOB_HOME>"),
        ("SWASM_HOME", "<SWASM_HOME>"),
        ("LOCALAPPDATA", "<LOCALAPPDATA>"),
        ("TEMP", "<TEMP>"),
        ("TMP", "<TEMP>"),
        ("USERPROFILE", "<USERPROFILE>"),
    )
    for var, token in candidates:
        raw = os.environ.get(var, "").strip()
        if raw and len(raw) >= 4:
            norm_bs = raw.rstrip("\\/")
            norm_fs = norm_bs.replace("\\", "/")
            pairs.append((norm_bs, token))
            if norm_fs != norm_bs:
                pairs.append((norm_fs, token))
    try:
        home = str(Path.home()).rstrip("\\/")
        if len(home) >= 4:
            pairs.append((home, "<USERPROFILE>"))
            home_fs = home.replace("\\", "/")
            if home_fs != home:
                pairs.append((home_fs, "<USERPROFILE>"))
    except RuntimeError:
        pass
    # Replace longest paths first so nested folders (e.g. LOCALAPPDATA) keep specific tokens.
    dedup: dict[str, str] = {}
    for needle, token in pairs:
        key = needle.casefold()
        if key not in dedup:
            dedup[key] = token
    # Preserve original needles sorted by length descending.
    ordered: list[tuple[str, str]] = []
    seen: set[str] = set()
    for needle, token in sorted(pairs, key=lambda item: len(item[0]), reverse=True):
        key = needle.casefold()
        if key not in seen:
            seen.add(key)
            ordered.append((needle, token))
    return ordered


def sanitize_text(text: str, extra_redact: Iterable[str] = ()) -> str:
    """Remove absolute paths, then redact user-specified terms."""
    if not text:
        return ""
    custom = sorted({w for w in extra_redact if w and w.strip()}, key=len, reverse=True)
    roots = _env_replacements()

    def path_token(match: re.Match) -> str:
        path = match.group().replace("\\", "/").casefold()
        label = "<PATH>"
        if path.startswith("//"):
            label = "<UNC_SHARE>"
        elif re.match(r"(?:[a-z]:/users/|/home/|/users/)", path):
            label = "<USERPROFILE>"
        for needle, token in roots:
            root = needle.replace("\\", "/").casefold()
            if path == root or path.startswith(root + "/"):
                label = token
                break
        if any(word.casefold() in path for word in custom):
            label += " <REDACTED>"
        return label

    out = _PATH_RE.sub(path_token, str(text))
    for word in custom:
        out = _replace_ci(out, word, "<REDACTED>")
    return out


def hints_disabled() -> bool:
    return os.environ.get("SWJOB_NO_FEEDBACK_HINT", "").strip() == "1"


def should_suggest_feedback(exc: BaseException) -> bool:
    """Return True only for unexpected/internal failures, not routine CLI usage errors."""
    if hints_disabled():
        return False
    if isinstance(exc, (KeyboardInterrupt, SystemExit, argparse.ArgumentError)):
        return False
    # json.JSONDecodeError subclasses ValueError, so check it before ValueError.
    if isinstance(exc, json.JSONDecodeError):
        return True
    if isinstance(exc, (ValueError, FileNotFoundError)):
        return False
    return True


def build_feedback_hint(command: str = "", job: str = "", kind: str = "issue") -> dict:
    """Build a structured JSON hint guiding the user/AI to submit a sanitized Issue or PR."""
    if job:
        helper_cmd = f"swmodel.cmd feedback --job {job}"
    elif kind == "pr":
        helper_cmd = "swmodel.cmd feedback --pr"
    else:
        helper_cmd = "swmodel.cmd feedback"
    hint = {
        "action": "report_issue_or_pr",
        "repo": REPO,
        "issue_url": ISSUE_URL,
        "pr_url": PR_URL,
        "helper_command": helper_cmd,
        "message": (
            f"如确认为脚手架缺陷或环境兼容问题，可运行 `{helper_cmd}` 生成脱敏草稿并提交 Issue；"
            "若已在本地修复并通过离线测试，欢迎运行 `swmodel.cmd feedback --pr` 提交 PR"
            "（提交前请核对脱敏内容并经用户确认，勿附涉密模型）。"
        ),
    }
    if command:
        hint["command"] = sanitize_text(command)
    return hint


def stderr_hint(hint: dict) -> str:
    cmd = hint.get("helper_command", "swmodel.cmd feedback")
    return f"[solidworks-agent] 疑似脚手架异常，可运行 {cmd} 生成脱敏 Issue/PR 草稿：{ISSUE_URL}"


def _job_home() -> Path:
    raw = os.environ.get("SWJOB_HOME", "").strip()
    if raw:
        return Path(raw).expanduser()
    local = os.environ.get("LOCALAPPDATA", "").strip()
    if local:
        return Path(local) / "SwJob"
    return Path.home() / "AppData" / "Local" / "SwJob"


def _validate_job_id(job_id: str) -> str:
    cleaned = job_id.strip()
    if not _SAFE_JOB_ID_RE.match(cleaned) or ".." in cleaned or cleaned in {".", ".."}:
        raise ValueError(f"非法任务 ID：{job_id}")
    return cleaned


def _git_output(cwd: Path, args: list[str], timeout: int = 5, strip_output: bool = True) -> str | None:
    try:
        proc = subprocess.run(
            ["git", *args],
            cwd=str(cwd),
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=timeout,
            check=False,
        )
    except (OSError, subprocess.SubprocessError):
        return None
    if proc.returncode != 0:
        return None
    return proc.stdout.strip() if strip_output else proc.stdout.rstrip("\r\n")


def _sanitize_obj(obj, extra_redact: Iterable[str], *, keep_keys: bool = False):
    if isinstance(obj, str):
        return sanitize_text(obj, extra_redact)
    if isinstance(obj, list):
        return [_sanitize_obj(x, extra_redact, keep_keys=keep_keys) for x in obj]
    if isinstance(obj, dict):
        return {(k if keep_keys else sanitize_text(str(k), extra_redact)):
                _sanitize_obj(v, extra_redact, keep_keys=keep_keys) for k, v in obj.items()}
    return obj


def _collect_env(run_doctor: bool = True, root: Path | None = None) -> dict:
    base = root or Path(__file__).resolve().parents[1]
    env: dict = {
        "os": platform.platform(),
        "python": platform.python_version(),
        "git_commit": _git_output(base, ["rev-parse", "--short", "HEAD"]) or "",
    }
    if run_doctor:
        exe = base / "app" / "bin" / "swjob.exe"
        if exe.is_file():
            child_env = dict(os.environ, SWJOB_OFFLINE_ONLY="1")
            try:
                proc = subprocess.run(
                    [str(exe), "doctor", "--json"],
                    capture_output=True,
                    text=True,
                    encoding="utf-8",
                    errors="replace",
                    env=child_env,
                    timeout=10,
                    check=False,
                )
                if proc.returncode == 0 and proc.stdout.strip():
                    raw = json.loads(proc.stdout.lstrip("\ufeff"))
                    if isinstance(raw, dict):
                        safe = {k: raw[k] for k in _DOCTOR_SAFE_FIELDS if k in raw}
                        env["doctor"] = safe
            except (OSError, subprocess.SubprocessError, json.JSONDecodeError):
                pass
    return env


def _exit_label(state: dict, key: str) -> str:
    proc = state.get(key)
    if not isinstance(proc, dict):
        return "not_started"
    if "cleanup_error" in proc:
        return "cleanup_failed"
    events = proc.get("fault_events")
    if isinstance(events, list) and events:
        return "windows_fault"
    exit_val = str(proc.get("exit", "unknown"))
    if exit_val == "clean" and not proc.get("exit_signalled"):
        return "unconfirmed"
    return exit_val


def _collect_job(job_id: str, extra_redact: list[str]) -> dict:
    safe_id = _validate_job_id(job_id)
    job_dir = _job_home() / "jobs" / safe_id
    state_file = job_dir / "state.json"
    if not state_file.is_file():
        return {"id": safe_id, "found": False, "note": "未在当前 SWJOB_HOME 找到 state.json"}
    state = json.loads(state_file.read_text(encoding="utf-8-sig"))
    err = state.get("error")
    safe_err = None
    if isinstance(err, dict):
        safe_err = {
            "code": str(err.get("code", "")),
            "message": str(err.get("message", "")),
            "hresult": str(err.get("hresult", "")),
        }
    # Event detail, file and configuration can carry project/model names even
    # when the event has no absolute path. Keep the small diagnostic subset.
    last_op = state.get("last_operation")
    safe_last_op = ""
    if isinstance(last_op, dict):
        fields = {k: last_op[k] for k in ("op", "stage", "step", "elapsed_ms")
                  if isinstance(last_op.get(k), (str, int, float))}
        if fields:
            safe_last_op = json.dumps(_sanitize_obj(fields, extra_redact, keep_keys=True), ensure_ascii=False)
    error_tail: list[str] = []
    attempt_raw = str(state.get("attempt", "")).strip()
    if attempt_raw:
        attempt_dir = Path(attempt_raw)
        # Only inspect error.txt if it lives inside the job directory.
        try:
            if attempt_dir.resolve().is_relative_to(job_dir.resolve()):
                err_txt = attempt_dir / "error.txt"
                if err_txt.is_file() and err_txt.resolve().is_relative_to(job_dir.resolve()):
                    lines = err_txt.read_text(encoding="utf-8", errors="replace").splitlines()
                    error_tail = lines[-20:]
        except (OSError, ValueError):
            pass
    return {
        "id": safe_id,
        "found": True,
        "state": state.get("state", ""),
        "engine": state.get("engine", ""),
        "profile": state.get("profile", ""),
        "attempt_number": state.get("number"),
        "error": safe_err,
        "model_exit": "abnormal" if "postmortem" in state else _exit_label(state, "session"),
        "reopen_exit": _exit_label(state, "reopen_session"),
        "last_operation": safe_last_op,
        "error_tail": error_tail,
    }


def _porcelain_paths(data: str):
    # Git's -z form puts the destination first, followed by a separate
    # NUL-terminated source for renames/copies. No quotePath escapes.
    records = iter(data.split("\0"))
    for entry in records:
        if len(entry) < 4:
            continue
        if any(flag in "RC" for flag in entry[:2]):
            next(records, None)
        yield entry[3:]


def _collect_pr_status(repo_dir: Path, extra_redact: list[str]) -> dict:
    porcelain = _git_output(repo_dir, ["status", "--porcelain=v1", "-z", "--untracked-files=all"],
                            strip_output=False)
    if porcelain is None:
        return {"git_repo": False, "changed_files": [], "cad_warnings": [], "diff_stat": ""}
    changed: list[str] = []
    cad_warnings: list[str] = []
    for rel in _porcelain_paths(porcelain):
        safe_rel = sanitize_text(rel, extra_redact)
        changed.append(safe_rel)
        if Path(rel).suffix.lower() in CAD_EXTENSIONS:
            cad_warnings.append(safe_rel)
    diff_stat = _git_output(repo_dir, ["diff", "--shortstat"]) or ""
    return {
        "git_repo": True,
        "changed_files": changed,
        "cad_warnings": cad_warnings,
        "diff_stat": sanitize_text(diff_stat, extra_redact),
    }


def _render_issue_markdown(payload: dict) -> str:
    env = payload["env"]
    doc = env.get("doctor") or {}
    job = payload.get("job")
    lines = [
        "### 想完成什么？实际发生了什么？",
        "",
        payload["summary"] or "<!-- 写出预期和实际结果，报错时保留错误码。 -->",
        "",
    ]
    if payload.get("error"):
        lines.extend(["报错信息：", "", "```text", payload["error"], "```", ""])
    if job:
        lines.extend(["任务摘要（已脱敏）：", ""])
        if not job.get("found"):
            lines.append(f"- 任务 `{job['id']}`：{job.get('note', '未找到记录')}")
        else:
            lines.append(f"- 任务 ID：`{job['id']}` / 状态：`{job['state']}` / 引擎：`{job['engine']}` / 配置：`{job['profile']}`")
            lines.append(f"- 尝试次数：`{job.get('attempt_number')}` / model_exit：`{job.get('model_exit')}` / reopen_exit：`{job.get('reopen_exit')}`")
            if job.get("error"):
                e = job["error"]
                lines.append(f"- 错误：`{e.get('code')}` (`{e.get('hresult')}`) — {e.get('message')}")
            if job.get("last_operation"):
                lines.append(f"- 最后操作：`{job['last_operation']}`")
            if job.get("error_tail"):
                lines.extend(["", "```text", *job["error_tail"], "```"])
        lines.append("")
    lines.extend(
        [
            "### 怎么复现？",
            "",
            f"`{payload['command']}`" if payload.get("command") else "<!-- 贴一条命令或几步操作。用 MCP 时可附客户端名和工具名。 -->",
            "",
            "### 使用环境",
            "",
            f"- SolidWorks Agent 版本：`{doc.get('version', '未知')}`" + (f"（commit `{env['git_commit']}`）" if env.get("git_commit") else ""),
            f"- SOLIDWORKS 版本：`{doc.get('sw_version', '未知')}`（`engine_default={doc.get('engine_default', '未知')}`, `inproc_ready={doc.get('inproc_ready', '未知')}`, `lock_state={doc.get('lock_state', '未知')}`）",
            f"- Windows / Python：`{env.get('os', '未知')}` / Python `{env.get('python', '未知')}`",
            "",
            "> 提交前请再次核对已去除私人路径、用户名和项目名；涉密模型请留在本地，不要上传 CAD 原件。",
            "",
        ]
    )
    return "\n".join(lines)


def _render_pr_markdown(payload: dict) -> str:
    pr = payload["pr"]
    lines = [
        "## 解决了什么问题？",
        "",
        payload["summary"] or "<!-- 有关联 Issue 可以写 #编号。 -->",
        "",
        "## 改了什么？",
        "",
    ]
    if pr.get("cad_warnings"):
        lines.extend(
            [
                "> **警告：检测到以下 CAD/导出文件处于改动列表中，请确认不要误提交涉密或大体积模型文件：**",
                "> " + "、".join(f"`{p}`" for p in pr["cad_warnings"]),
                "",
            ]
        )
    if pr.get("changed_files"):
        lines.extend(["变更文件：", ""])
        for rel in pr["changed_files"]:
            lines.append(f"- `{rel}`")
        lines.append("")
    else:
        lines.extend(["<!-- 用一个具体例子说明改前和改后的差别。 -->", ""])
    if pr.get("diff_stat"):
        lines.extend(["```text", pr["diff_stat"], "```", ""])
    lines.extend(
        [
            "## 怎么验证的？",
            "",
            "```powershell",
            r".\app\build.ps1 -DirectOnly",
            r"py -3.12 app\tests\offline.py",
            r"py -3.12 app\tests\offline_native.py",
            r"py -3.12 app\tests\offline_migration.py",
            r"py -3.12 app\tests\profile_mode.py",
            r'py -3.12 -m unittest discover -s app\tests -p "test_*.py"',
            "```",
            "",
            f"详见贡献指南：{CONTRIBUTING_URL}",
            "",
        ]
    )
    return "\n".join(lines)


def _gh_command(mode: str, title: str, out_file: str, redact: list[str]) -> str:
    # This example is for PowerShell. Never copy an absolute output path
    # into the shareable payload, even if the report itself stays local.
    def literal(value: str) -> str:
        return "'" + value.replace("'", "''") + "'"

    body = f"<{mode}-draft.md>"
    if out_file and not re.search(r"[\\/\r\n:]", out_file):
        body = sanitize_text(out_file, redact)
    return f"gh {mode} create --repo {REPO} --title {literal(title)} --body-file {literal(body)}"


def build_payload(
    *,
    job_id: str = "",
    command: str = "",
    error: str = "",
    summary: str = "",
    redact: Iterable[str] = (),
    pr_mode: bool = False,
    run_doctor: bool = True,
    repo_dir: Path | None = None,
    out_file: str = "",
) -> dict:
    extra = [w for w in redact if w]
    root = repo_dir or Path(__file__).resolve().parents[1]
    env = _collect_env(run_doctor=run_doctor, root=root)
    payload: dict = {
        "mode": "pr" if pr_mode else "issue",
        "repo": REPO,
        "summary": sanitize_text(summary, extra),
        "command": sanitize_text(command, extra),
        "error": sanitize_text(error, extra),
        "env": _sanitize_obj(env, extra, keep_keys=True),
    }
    summary = payload["summary"].strip()
    if pr_mode:
        payload["pr"] = _collect_pr_status(root, extra)
        payload["title"] = (summary.splitlines()[0].strip() if summary else "chore: describe fix")[:80]
        payload["url"] = PR_URL
        payload["markdown"] = _render_pr_markdown(payload)
        payload["gh_command"] = _gh_command("pr", payload["title"], out_file, extra)
    else:
        if job_id:
            payload["job"] = _sanitize_obj(_collect_job(job_id, extra), extra, keep_keys=True)
        default_title = ""
        if payload.get("job", {}).get("error", {}) and payload["job"]["error"].get("code"):
            default_title = f"[{payload['job']['error']['code']}] "
        if summary.strip():
            default_title += summary.splitlines()[0].strip()
        elif payload.get("job", {}).get("error", {}) and payload["job"]["error"].get("message"):
            default_title += payload["job"]["error"]["message"].splitlines()[0].strip()
        payload["title"] = default_title.splitlines()[0][:80] if default_title else ""
        payload["url"] = ISSUE_URL + (f"&title={quote(payload['title'])}" if payload["title"] else "")
        payload["markdown"] = _render_issue_markdown(payload)
        title_arg = payload["title"] or "<简要现象>"
        payload["gh_command"] = _gh_command("issue", title_arg, out_file, extra)
    return payload


def run_cli(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(
        prog="feedback",
        description="生成脱敏的 GitHub Issue 或 PR 草稿（只读离线收集，不会启动 SolidWorks 或自动提交）。",
    )
    parser.add_argument("--job", default="", help="读取 SWJOB_HOME/jobs/<JOB> 的脱敏异常摘要")
    parser.add_argument("--command", default="", help="触发问题的命令或 MCP 工具调用")
    parser.add_argument("--error", default="", help="补充的报错文本（自动脱敏）")
    parser.add_argument("--summary", default="", help="预期/实际现象或本次修复说明")
    parser.add_argument("--redact", action="append", default=[], help="额外需要脱敏的词（可重复）")
    parser.add_argument("--pr", action="store_true", help="生成 PR 草稿并检查改动列表中是否混入 CAD 文件")
    parser.add_argument("--format", dest="fmt", choices=("markdown", "json"), default="markdown")
    parser.add_argument("--out", default="", help="将草稿写入指定文件（UTF-8）")
    parser.add_argument("--no-doctor", action="store_true", help="跳过 swjob.exe doctor 环境采集")
    parser.add_argument("--repo-dir", default="", help="用于 PR 改动扫描的 Git 仓库目录（默认当前脚手架目录）")
    args = parser.parse_args(argv)

    repo_dir = Path(args.repo_dir).resolve() if args.repo_dir else None
    payload = build_payload(
        job_id=args.job,
        command=args.command,
        error=args.error,
        summary=args.summary,
        redact=args.redact,
        pr_mode=args.pr,
        run_doctor=not args.no_doctor,
        repo_dir=repo_dir,
        out_file=args.out,
    )
    if args.out:
        out_path = Path(args.out)
        out_path.parent.mkdir(parents=True, exist_ok=True)
        content = (
            json.dumps(payload, ensure_ascii=False, indent=2) + "\n"
            if args.fmt == "json"
            else payload["markdown"]
        )
        out_path.write_text(content, encoding="utf-8")
        print(
            json.dumps(
                {
                    "ok": True,
                    "mode": payload["mode"],
                    "file": str(out_path.resolve()),
                    "url": payload["url"],
                    "gh_command": payload["gh_command"],
                    "cad_warnings": payload.get("pr", {}).get("cad_warnings", []),
                },
                ensure_ascii=False,
            )
        )
        return 0
    if args.fmt == "json":
        print(json.dumps(payload, ensure_ascii=False, indent=2))
    else:
        print(payload["markdown"])
        print(f"提交入口：{payload['url']}")
        print(f"参考命令：{payload['gh_command']}")
    return 0


def main(argv: list[str] | None = None) -> int:
    raw = list(sys.argv[1:] if argv is None else argv)
    if raw and raw[0].lower() == "feedback":
        raw = raw[1:]
    try:
        return run_cli(raw)
    except ValueError as exc:
        print(json.dumps({"ok": False, "error": {"code": "ValueError", "detail": str(exc)}}, ensure_ascii=False))
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
