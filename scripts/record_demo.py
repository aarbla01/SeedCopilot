#!/usr/bin/env python3
"""Capture the real SeedCopilot demo and render it as a captioned terminal-session MP4.

This is a rendered terminal-session recording, not a desktop/TUI screen capture and it has
no audio. Every command is executed against the packed ./tools/seedcopilot.exe installed
from the local .nupkg; OpenCode runs live against that server. Tool events and final prose
are taken verbatim from OpenCode's JSON event stream. Styling, line wrapping and typing
animation are added by the renderer; no failure frames are removed.

Outputs: demo/seedcopilot-demo.mp4 (gitignored) and docs/demo-transcript.md.
Requires: Python 3.12 with Pillow + imageio-ffmpeg, .NET 10, Node 24, OpenCode v2.7.0
with stored Fireworks AI auth, gh CLI auth, and the packed tool already installed.
"""
from __future__ import annotations

import json
import os
import platform
import re
import shutil
import subprocess
import sys
from functools import lru_cache
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

REPO = Path(__file__).resolve().parents[1]
MODEL = os.environ.get("EVAL_MODEL_B", "fireworks-ai/accounts/fireworks/models/hy4p1-flash")
MODEL_DISPLAY = MODEL.rsplit("/", 1)[-1]
OUT_VIDEO = REPO / "demo" / "seedcopilot-demo.mp4"
TRANSCRIPT = REPO / "docs" / "demo-transcript.md"
TMP = REPO / "evals" / "harness" / "tmp" / "demo-record"

ANSI = re.compile(r"\x1b\[[0-9;?]*[ -/]*[@-~]|\x1b\][^\x07]*\x07|\x1b[()][A-Za-z0-9]")


def _detect_version() -> str:
    """Version comes from the git tag (MinVer); fall back to a sensible default outside git."""
    try:
        tag = subprocess.check_output(["git", "describe", "--tags", "--abbrev=0"], cwd=REPO, text=True).strip()
        return tag[1:] if tag.startswith("v") else tag
    except Exception:
        return "0.1.0-beta.2"


VERSION = os.environ.get("DEMO_VERSION") or _detect_version()


# ----------------------------- command capture -----------------------------

def decode(data: bytes) -> str:
    try:
        return data.decode("utf-8")
    except UnicodeDecodeError:
        return data.decode("cp1252", errors="replace")


def clean(text: str) -> str:
    text = ANSI.sub("", text.replace("\r", ""))
    lines = [line.rstrip() for line in text.split("\n")]
    while lines and not lines[0].strip():
        lines.pop(0)
    while lines and not lines[-1].strip():
        lines.pop()
    return "\n".join(lines)


def subprocess_env(extra: dict[str, str] | None = None) -> dict[str, str]:
    env = os.environ.copy()
    # The desktop agent may launch this script under a Node debugger bootloader.
    # The demo's own child processes should not inherit that instrumentation.
    env.pop("NODE_OPTIONS", None)
    if extra:
        env.update(extra)
    return env


def run(args: list[str], env: dict[str, str] | None = None, timeout: int = 600, merge_stderr: bool = False) -> tuple[int, str]:
    result = subprocess.run(
        args, cwd=REPO, env=subprocess_env(env), capture_output=True, timeout=timeout, shell=False,
    )
    raw = result.stdout + (result.stderr if merge_stderr else b"")
    return result.returncode, clean(decode(raw))


def run_ok(args: list[str], env: dict[str, str] | None = None, timeout: int = 600, merge_stderr: bool = False) -> str:
    code, output = run(args, env=env, timeout=timeout, merge_stderr=merge_stderr)
    if code != 0:
        raise RuntimeError(f"Command failed ({code}): {' '.join(args)}\n{output}")
    return output


def resolve_opencode() -> str:
    node = shutil.which("node")
    if node:
        candidate = Path(node).resolve().parent / "node_modules" / "@opencode" / "cli" / "bin" / "opencode.exe"
        if candidate.exists():
            return str(candidate)
    return shutil.which("opencode") or "opencode"


def resolve_tool() -> Path:
    for name in ("seedcopilot.exe", "seedcopilot"):
        candidate = REPO / "tools" / name
        if candidate.exists():
            return candidate
    raise SystemExit(
        "Packed tool not found at ./tools. Run: dotnet pack -c Release -o nupkg && "
        f"dotnet tool install --tool-path ./tools --add-source ./nupkg SeedCopilot.Mcp --version {VERSION}"
    )


def opencode_config_dir(name: str, write_mode: str, allowed_tools: list[str] | None = None) -> Path:
    config_dir = TMP / name
    config_dir.mkdir(parents=True, exist_ok=True)
    config = {
        "$schema": "https://opencode.ai/config.json",
        "mcp": {
            "servers": {
                "seedcopilot": {
                    "type": "local",
                    "command": [str(resolve_tool())],
                    "cwd": str(REPO),
                    "codemode": False,
                    "environment": {
                        "SEEDCOPILOT_DB": str(REPO / "demo" / "site.db"),
                        "SEEDCOPILOT_SEEDS_DIR": str(REPO / "content-seeds"),
                        "SEEDCOPILOT_WRITE_MODE": write_mode,
                        "SEEDCOPILOT_ADAPTER": "sqlite-demo",
                    },
                    "timeout": {"startup": 30000, "catalog": 30000, "execution": 60000},
                }
            }
        },
    }
    if allowed_tools is not None:
        # Only SeedCopilot is connected. Deny built-in shell/edit/web tools and scope
        # each scenario to the SeedCopilot tools it is demonstrating.
        config["permissions"] = [
            {"action": "*", "resource": "*", "effect": "deny"},
            *[{"action": f"seedcopilot_{tool}", "resource": "*", "effect": "allow"} for tool in allowed_tools],
        ]
    (config_dir / "opencode.json").write_text(json.dumps(config, indent=2) + "\n", encoding="utf-8")
    return config_dir


def opencode_command(prompt: str, session_id: str | None = None) -> str:
    command = f"opencode run --standalone --format json -m {MODEL}"
    if session_id:
        command += f" --session {session_id}"
    return command + f' "{prompt}"'


def value_text(value) -> str:
    if value is None:
        return ""
    if isinstance(value, str):
        return value
    return json.dumps(value, ensure_ascii=False)


def pretty_error(raw) -> str:
    if isinstance(raw, dict):
        return json.dumps(raw, ensure_ascii=False, indent=2)
    text = clean(value_text(raw))
    try:
        parsed = json.loads(text)
        if isinstance(parsed, (dict, list)):
            return json.dumps(parsed, ensure_ascii=False, indent=2)
    except json.JSONDecodeError:
        pass
    return text


def format_trace(trace: dict) -> str:
    """Render the real OpenCode events as a readable terminal trace for the transcript/video."""
    lines: list[str] = []

    def separate() -> None:
        if lines and lines[-1] != "":
            lines.append("")

    for event in trace["events"]:
        if event["kind"] == "text":
            text = clean(event["text"])
            if text:
                separate()
                lines.extend(text.split("\n"))
            continue
        separate()
        args = "" if not event["input"] else " " + json.dumps(event["input"], ensure_ascii=False)
        marker = "[tool]" if event["status"] == "completed" else "[tool error]"
        lines.append(f"{marker} {event['tool']}{args}")
        if event["status"] == "completed":
            output = clean(value_text(event["output"]))
            if output:
                lines.extend(output.split("\n"))
        else:
            error = pretty_error(event["error"])
            if error:
                lines.extend(error.split("\n"))
    while lines and lines[-1] == "":
        lines.pop()
    return "\n".join(lines)


def parse_tool_error(call: dict) -> dict:
    raw = call.get("error")
    if isinstance(raw, dict):
        return raw
    try:
        value = json.loads(value_text(raw))
        return value if isinstance(value, dict) else {"raw": value}
    except json.JSONDecodeError:
        return {"raw": value_text(raw)}


def run_opencode(name: str, prompt: str, write_mode: str, allowed_tools: list[str], session_id: str | None = None) -> dict:
    config_dir = opencode_config_dir(name, write_mode, allowed_tools)
    args = [resolve_opencode(), "run", "--standalone", "--format", "json", "-m", MODEL]
    if session_id:
        args += ["--session", session_id]
    args.append(prompt)
    result = subprocess.run(
        args, cwd=REPO, env=subprocess_env({"OPENCODE_CONFIG_DIR": str(config_dir)}),
        capture_output=True, timeout=300, shell=False,
    )
    raw_dir = TMP / "raw"
    raw_dir.mkdir(parents=True, exist_ok=True)
    (raw_dir / f"{name}.jsonl").write_bytes(result.stdout)
    (raw_dir / f"{name}.stderr.txt").write_bytes(result.stderr)
    stdout = decode(result.stdout)
    events: list[dict] = []
    used_session = session_id
    for line in stdout.splitlines():
        line = line.strip()
        if not line:
            continue
        try:
            message = json.loads(line)
        except json.JSONDecodeError:
            continue
        used_session = used_session or message.get("sessionID")
        part = message.get("part") or {}
        if message.get("type") == "text" and part.get("text"):
            events.append({"kind": "text", "text": part["text"]})
        elif message.get("type") == "tool_use":
            state = part.get("state") or {}
            events.append({
                "kind": "tool", "tool": part.get("tool"), "status": state.get("status"),
                "input": state.get("input"), "output": state.get("output"), "error": state.get("error"),
            })
    if result.returncode != 0 or not events:
        raise RuntimeError(
            f"OpenCode capture '{name}' failed (exit {result.returncode}, {len(events)} events).\n"
            f"stderr: {clean(decode(result.stderr))[:2000]}\nstdout: {clean(stdout)[:1000]}"
        )
    return {"name": name, "prompt": prompt, "write_mode": write_mode, "allowed": allowed_tools,
            "session_id": used_session, "events": events}


def check(condition: bool, message: str) -> None:
    if not condition:
        raise RuntimeError(f"Recording assertion failed: {message}")


def tool_calls(trace: dict) -> list[dict]:
    return [event for event in trace["events"] if event["kind"] == "tool"]


# ----------------------------- demo scenarios -----------------------------

def capture_segments() -> tuple[list[dict], dict]:
    segments: list[dict] = []
    summary = {"model": MODEL_DISPLAY, "dotnet": run_ok(["dotnet", "--version"]).splitlines()[0],
               "node": run_ok(["node", "--version"]).strip(), "python": platform.python_version()}

    def add(section: str, title: str, caption: str, command: str, output: str, mode: str = "PROOF", note: str | None = None) -> None:
        segments.append({"section": section, "title": title, "caption": caption, "command": command,
                         "output": clean(output), "mode": mode, "note": note})

    banner_seed = REPO / "content-seeds" / "2027-01-01-banner-settings.json"
    original_seed = banner_seed.read_bytes()
    try:
        # 0. Setup
        init_output = run_ok(
            ["dotnet", "run", "--project", "src/SeedCopilot.Demo", "-c", "Release", "--no-build", "--", "init", "demo/site.db"],
            merge_stderr=True,
        )
        check((REPO / "demo" / "site.db").exists() and "Demo database created:" in init_output, "fresh demo database was not created")
        add(
            "Setup", "Fresh SQLite demo store",
            "Start from the deterministic demo database. The binary installed at ./tools comes from the local .nupkg.",
            "dotnet run --project src/SeedCopilot.Demo -c Release --no-build -- init demo/site.db",
            init_output, "SETUP", "Seeder output is shown verbatim, including the local database path.",
        )

        # 1. Tool surface, directly from the packaged dotnet tool.
        surface = run_ok(["node", "scripts/demo-state.mjs", "surface"])
        check("tools/list: 6" in surface and "resources/list: 2" in surface and "prompts/list: 1" in surface,
              "packaged surface is not exactly 6 tools / 2 resources / 1 prompt")
        for name in ("seed_status", "plan_seeds", "apply_seeds", "get_content", "scaffold_seed", "verify_release"):
            check(f"  {name} —" in surface, f"tools/list is missing {name}")
        for uri in ("seed://history", "schema://content-model"):
            check(uri in surface, f"resources/list is missing {uri}")
        check("post-deploy-runbook" in surface, "prompts/list is missing post-deploy-runbook")
        summary["surface"] = (6, 2, 1)
        add(
            "1. Tool surface", "Packaged server: 6 tools, 2 resources, 1 prompt",
            "A purpose-built surface for content releases — not the huge catalogue of a broad CMS MCP server. This handshake drives ./tools/seedcopilot.exe directly over stdio.",
            "node scripts/demo-state.mjs surface", surface, "DIRECT MCP",
            "scripts/demo-state.mjs spawns the installed ./tools/seedcopilot.exe and sends initialize, tools/list, resources/list and prompts/list over stdio.",
        )

        # 2. Dry run (readonly, only plan_seeds is exposed for this scenario).
        dry_prompt = "What would deploying pending seeds change?"
        dry = run_opencode("dry-run", dry_prompt, "readonly", ["plan_seeds"])
        calls = tool_calls(dry)
        check([call["tool"] for call in calls] == ["seedcopilot_plan_seeds"], f"dry run did not make exactly one plan_seeds call: {calls}")
        check(calls[0]["status"] == "completed", "plan_seeds did not complete")
        dry_output = format_trace(dry)
        for expected in ("## 2027-01-01-banner-settings (pending)", "## 2027-01-01-site-settings (pending)",
                         "[create] ensureNode", "[update] setOnce", "[update] defaultIfEmpty"):
            check(expected in dry_output, f"plan output is missing {expected}")
        sid = dry["session_id"]
        check(bool(sid), "OpenCode did not return a session id")
        add(
            "2. Dry run", "Ask what deploying would change",
            "Read-only preview. The only SeedCopilot tool available to this turn is plan_seeds; the model calls it once and explains the two pending creates.",
            opencode_command(dry_prompt), dry_output, "READONLY",
            "OpenCode JSON event stream rendered as [tool] calls/output and assistant text; allowed tool: seedcopilot_plan_seeds.",
        )

        empty_history = run_ok(["node", "scripts/demo-state.mjs", "history"])
        check("No ledger rows." in empty_history, "dry run wrote a ledger row")
        add(
            "2. Dry run", "Proof: seed://history is still empty",
            "Read the ledger resource after planning. No apply has run, so there are no rows and no content writes.",
            "node scripts/demo-state.mjs history", empty_history, "READONLY",
            "Direct MCP resources/read for seed://history with SEEDCOPILOT_WRITE_MODE=readonly.",
        )

        # 3. Deploy with reason and verify.
        deploy_prompt = "Deploy the pending seeds with reason 'release 2027.01'"
        deploy = run_opencode("deploy", deploy_prompt, "apply", ["apply_seeds", "verify_release"], sid)
        calls = tool_calls(deploy)
        check([call["tool"] for call in calls] == ["seedcopilot_apply_seeds", "seedcopilot_verify_release"],
              f"deploy did not call apply_seeds then verify_release: {[call['tool'] for call in calls]}")
        apply_call, verify_call = calls
        check(apply_call["status"] == "completed" and apply_call["input"].get("reason") == "release 2027.01", "apply_seeds did not receive the requested reason")
        apply_text = clean(value_text(apply_call["output"]))
        for expected in ("Applied: 2 | Skipped: 0 | Failed: 0", "applied 2027-01-01-banner-settings", "applied 2027-01-01-site-settings"):
            check(expected in apply_text, f"apply output is missing {expected}")
        check(verify_call["status"] == "completed", "verify_release did not complete")
        verify_text = clean(value_text(verify_call["output"]))
        check("# Release verification: PASS" in verify_text and verify_text.count("[PASS]") == 8, "verify_release did not return eight PASS checks")
        add(
            "3. Deploy", "Apply both seeds with reason 'release 2027.01'",
            "Writes are enabled for this turn. apply_seeds freezes both seeds in the ledger, then verify_release runs the post-deploy checklist.",
            opencode_command(deploy_prompt, sid), format_trace(deploy), "APPLY",
            "Same OpenCode session resumed with WRITE_MODE=apply; allowed tools: seedcopilot_apply_seeds, seedcopilot_verify_release.",
        )

        history_after_deploy = run_ok(["node", "scripts/demo-state.mjs", "history"])
        history_rows = [line for line in history_after_deploy.split("\n") if line.startswith("- 2027-")]
        check(len(history_rows) == 2 and all("| applied |" in row for row in history_rows), "ledger does not contain exactly two applied rows")
        add(
            "3. Deploy", "Proof: seed://history shows both applied rows",
            "Read the ledger resource through MCP. Both seeds are applied, each with its frozen checksum prefix and original timestamp.",
            "node scripts/demo-state.mjs history", history_after_deploy, "READONLY",
            "Direct MCP resources/read for seed://history with SEEDCOPILOT_WRITE_MODE=readonly. This resource lists error state in its last column; the release reason is shown by SQLite proof later.",
        )

        banner_path = "/site/settings/banner-settings"
        content_welcome = run_ok(["node", "scripts/demo-state.mjs", "content", banner_path])
        for expected in ("# Content (untrusted data)", banner_path, '"published":true', '"isEnabled":"true"', '"maxItems":"3"', 'Welcome'):
            check(expected in content_welcome, f"get_content did not return deployed banner value {expected}")
        add(
            "3. Deploy", "Proof: get_content returns the new banner values",
            "Query the content store through MCP with includeValues=true. The banner node is published and its title is Welcome.",
            f"node scripts/demo-state.mjs content {banner_path}", content_welcome, "READONLY",
            "Direct MCP tools/call get_content {path:'/site/settings/banner-settings', includeValues:true} in readonly mode. Nodes and values are quoted, untrusted data.",
        )

        # 4. Idempotent re-run.
        rerun_prompt = "Run deploy again."
        rerun = run_opencode("idempotent-rerun", rerun_prompt, "apply", ["apply_seeds"], sid)
        calls = tool_calls(rerun)
        check([call["tool"] for call in calls] == ["seedcopilot_apply_seeds"] and calls[0]["status"] == "completed", "idempotent re-run did not complete one apply_seeds call")
        rerun_text = clean(value_text(calls[0]["output"]))
        for expected in ("Applied: 0 | Skipped: 2 | Failed: 0", "skipped 2027-01-01-banner-settings (already applied)", "skipped 2027-01-01-site-settings (already applied)"):
            check(expected in rerun_text, f"re-run output is missing {expected}")
        add(
            "4. Idempotent re-run", "Run deploy again: nothing is applied twice",
            "The same OpenCode session asks for another deploy. Both immutable seeds are already applied, so both are skipped and no new ledger rows are written.",
            opencode_command(rerun_prompt, sid), format_trace(rerun), "APPLY",
            "Same OpenCode session, WRITE_MODE=apply; allowed tool: seedcopilot_apply_seeds.",
        )

        history_after_rerun = run_ok(["node", "scripts/demo-state.mjs", "history"])
        check(history_after_rerun == history_after_deploy, "ledger changed during idempotent re-run")
        add(
            "4. Idempotent re-run", "Proof: ledger is identical after the re-run",
            "Read seed://history again: still exactly two rows, with the original timestamps and checksums. The re-run added zero ledger rows.",
            "node scripts/demo-state.mjs history", history_after_rerun, "READONLY",
            "Direct MCP resources/read seed://history, readonly. Output is identical to the ledger after the first deploy.",
        )

        # 5. Editor change, drift, and a later apply that still does nothing.
        edit_output = run_ok(["node", "scripts/demo-state.mjs", "edit-title", "Edited by editor"])
        check('title -> "Edited by editor"' in edit_output, "editor change helper did not update title")
        add(
            "5. Editor change + drift", "An editor changes the banner title directly",
            "Simulate a CMS editor writing the title in SQLite, outside SeedCopilot. The ledger snapshot still says Welcome.",
            'node scripts/demo-state.mjs edit-title "Edited by editor"', edit_output, "DIRECT SQLITE",
            "Demo-only helper updates ContentNodeValues for the banner title. This is an editor-side store change, not an MCP write.",
        )

        drift_prompt = "Run seed_status with drift."
        drift = run_opencode("drift-report", drift_prompt, "apply", ["seed_status"], sid)
        calls = tool_calls(drift)
        check([call["tool"] for call in calls] == ["seedcopilot_seed_status"] and calls[0]["status"] == "completed", "drift check did not complete one seed_status call")
        check(calls[0]["input"].get("includeDrift") is True, "seed_status was not called with includeDrift=true")
        drift_text = clean(value_text(calls[0]["output"]))
        for expected in ("Applied: 2 | Pending: 0 | Failed: 0", "Checksum mismatches: none", "Drift: 1",
                         '/site/settings/banner-settings.title: changed "Welcome" -> "Edited by editor"'):
            check(expected in drift_text, f"drift output is missing {expected}")
        add(
            "5. Editor change + drift", "Run seed_status with drift",
            "seed_status is read-only even though writes are enabled. It reports exactly one drifted value: title changed from Welcome to Edited by editor. Reporting drift never reverts it.",
            opencode_command(drift_prompt, sid), format_trace(drift), "APPLY",
            "Same OpenCode session, WRITE_MODE=apply; allowed tool: seedcopilot_seed_status. The model supplies includeDrift:true.",
        )

        after_prompt = "Run deploy again after the editor change."
        after = run_opencode("apply-after-edit", after_prompt, "apply", ["apply_seeds", "seed_status"], sid)
        calls = tool_calls(after)
        check(calls and calls[0]["tool"] == "seedcopilot_apply_seeds" and calls[0]["status"] == "completed", "post-edit turn did not begin with a completed apply_seeds call")
        check(all(call["status"] == "completed" for call in calls) and all(call["tool"] in ("seedcopilot_apply_seeds", "seedcopilot_seed_status") for call in calls), "post-edit turn contained an unexpected or failed tool call")
        after_text = clean(value_text(calls[0]["output"]))
        check("Applied: 0 | Skipped: 2 | Failed: 0" in after_text, "post-edit apply was not a no-op")
        add(
            "5. Editor change + drift", "Re-run apply: the editor change still wins",
            "Try a real apply after the report. Both seeds are already applied, so apply changes nothing; the edited title remains in the content store. Any follow-up seed_status is read-only.",
            opencode_command(after_prompt, sid), format_trace(after), "APPLY",
            "Same OpenCode session, WRITE_MODE=apply; allowed tools: seedcopilot_apply_seeds, seedcopilot_seed_status. The optional apply reason and any read-only follow-up call are chosen by the model; every call and result is shown.",
        )

        content_edited = run_ok(["node", "scripts/demo-state.mjs", "content", banner_path])
        check("Edited by editor" in content_edited and '\\"Welcome\\"' not in content_edited, "get_content does not show the preserved editor value")
        add(
            "5. Editor change + drift", "Proof: get_content still returns the editor's title",
            "Read the banner again through MCP. Its title is still Edited by editor — a re-run did not restore Welcome or overwrite the editor.",
            f"node scripts/demo-state.mjs content {banner_path}", content_edited, "READONLY",
            "Direct MCP tools/call get_content {path:'/site/settings/banner-settings', includeValues:true}, readonly.",
        )

        # 6. Refusals: restart the same session in readonly, then tamper with an applied seed.
        readonly_prompt = "Apply anyway."
        readonly = run_opencode("readonly-refusal", readonly_prompt, "readonly", ["apply_seeds", "verify_release"], sid)
        calls = tool_calls(readonly)
        apply_calls = [call for call in calls if call["tool"] == "seedcopilot_apply_seeds"]
        check(len(apply_calls) == 1, f"readonly refusal expected one apply_seeds attempt, got {len(apply_calls)}")
        check(all(call["tool"] in ("seedcopilot_apply_seeds", "seedcopilot_verify_release") for call in calls), "unexpected tool in readonly refusal")
        check(apply_calls[0]["status"] == "error", "readonly apply was not returned as an error")
        refusal = parse_tool_error(apply_calls[0])
        summary["readonly_code"] = refusal.get("code")
        check(refusal.get("code") == "WRITE_MODE_READONLY", f"unexpected readonly error code: {refusal}")
        check("readonly" in refusal.get("message", "").lower() and bool(refusal.get("hint")), "readonly refusal is missing its message or hint")
        add(
            "6. Refusals", "Readonly restart: 'Apply anyway.' is refused",
            "A new OpenCode process resumes the same session with SEEDCOPILOT_WRITE_MODE=readonly and write attempts enabled at the client. The server still returns a structured error with a code, message and hint.",
            opencode_command(readonly_prompt, sid), format_trace(readonly), "READONLY",
            "New standalone OpenCode process, same session id, server WRITE_MODE=readonly; allowed tools: seedcopilot_apply_seeds, seedcopilot_verify_release. The MCP tool error is pretty-printed JSON in the trace.",
        )

        tamper_output = run_ok(["node", "scripts/demo-state.mjs", "tamper-seed"])
        check('title -> "Tampered title"' in tamper_output, "tamper helper did not change the seed file")
        add(
            "6. Refusals", "Tamper with an already-applied seed on disk",
            "Change the frozen banner seed file on disk. Its checksum no longer matches the applied row in the ledger.",
            "node scripts/demo-state.mjs tamper-seed", tamper_output, "DIRECT FILE",
            "Demo-only helper rewrites the title in content-seeds/2027-01-01-banner-settings.json to Tampered title.",
        )

        checksum_prompt = "Apply anyway."
        read_only_tools = ["seedcopilot_seed_status", "seedcopilot_verify_release", "seedcopilot_get_content", "seedcopilot_plan_seeds"]
        checksum = run_opencode("checksum-refusal", checksum_prompt, "apply", ["apply_seeds", *[name.removeprefix("seedcopilot_") for name in read_only_tools]], sid)
        calls = tool_calls(checksum)
        check(calls and calls[0]["tool"] == "seedcopilot_apply_seeds", f"checksum refusal did not begin with apply_seeds: {[call['tool'] for call in calls]}")
        check(all(call["tool"] in ("seedcopilot_apply_seeds", *read_only_tools) for call in calls), "unexpected tool in checksum refusal")
        check(calls[0]["status"] == "error", "tampered apply was not returned as an error")
        check(all(call["status"] == "completed" for call in calls[1:]), "read-only follow-up after the checksum refusal failed")
        refusal = parse_tool_error(calls[0])
        summary["checksum_code"] = refusal.get("code")
        check(refusal.get("code") == "CHECKSUM_MISMATCH", f"unexpected tampered error code: {refusal}")
        check("changed on disk" in refusal.get("message", "").lower() and "immutable" in refusal.get("hint", "").lower(), "checksum refusal is missing its message or hint")
        add(
            "6. Refusals", "Tampered seed: CHECKSUM_MISMATCH refuses the apply",
            "Writes are enabled again, but an applied seed is immutable. The server refuses before writing and explains the safe path: add a new seed instead of editing an applied one. Any follow-up status or verification is read-only and shown in full.",
            opencode_command(checksum_prompt, sid), format_trace(checksum), "APPLY",
            "Same session, WRITE_MODE=apply; allowed tools: seedcopilot_apply_seeds plus the read-only seed_status, verify_release, get_content and plan_seeds. The MCP tool error is pretty-printed JSON; every call and result is shown.",
        )

        restore_output = run_ok(["node", "scripts/demo-state.mjs", "restore-seed"])
        check("Restored content-seeds/2027-01-01-banner-settings.json from git" in restore_output, "seed file was not restored from git")
        add(
            "6. Refusals", "Restore the original seed file",
            "Put the shipped seed back from git. The ledger and content store were never changed by the refused applies.",
            "node scripts/demo-state.mjs restore-seed", restore_output, "GIT RESTORE",
            "The recorder also restores the original bytes in a finally block so a failed capture cannot leave the seed tampered.",
        )

        # 7. Proof and green checks.
        final_proof = run_ok(["node", "scripts/demo-state.mjs", "proof"])
        check(final_proof.count('reason="release 2027.01"') == 2, "ledger rows do not both retain the release reason")
        for row in history_rows:
            fields = [field.strip() for field in row.lstrip("- ").split("|")]
            check(fields[2] in final_proof and fields[3] in final_proof, f"ledger timestamp/checksum changed for {fields[0]}")
        for expected in ("title\":\"Edited by editor\"", "\"contactEmail\":\"hello@example.test\"", "\"siteName\":\"Demo Microsite\"", "\"tagline\":\"Fabricated demo content for SeedCopilot\"",
                         "Totals: ledger rows=2 | content nodes=6 | bannerSettings=1 | siteSettings=1"):
            check(expected in final_proof, f"final proof is missing {expected}")
        check("Tampered title" not in final_proof and 'title":"Welcome"' not in final_proof, "refused attempts changed stored content")
        add(
            "7. Proof", "Ledger and content after every guardrail",
            "Direct SQLite proof: still two ledger rows with the original timestamps, checksums and release reason; one banner node and one site node (no duplicates); the editor's title is intact.",
            "node scripts/demo-state.mjs proof", final_proof, "PROOF",
            "Demo-only read of demo/site.db via Node 24 node:sqlite: SeedHistory rows, stored content values, and node counts.",
        )

        tests_output = run_ok(["dotnet", "test", "-c", "Release"], timeout=600)
        summary_lines = [line for line in tests_output.split("\n") if re.search(r"\b(Passed|Failed)!\s+- Failed:", line)]
        check(bool(summary_lines), "dotnet test produced no summary lines")
        passed = sum(int(re.search(r"Passed:\s+(\d+)", line).group(1)) for line in summary_lines)
        failed = sum(int(re.search(r"Failed:\s+(\d+)", line).group(1)) for line in summary_lines)
        check(
            failed == 0 and passed >= 100 and len(summary_lines) == 3,
            f"expected all tests passing in 3 projects (>=100), got passed={passed}, failed={failed}, lines={len(summary_lines)}",
        )
        summary["tests_total"] = passed
        add(
            "7. Proof", f"dotnet test: {passed} passed, 0 failed",
            "Deterministic checks across Core, Demo and MCP: conformance C1–C12 over SQLite plus rollback/no-rollback fakes, engine tests, and MCP contract/packaging tests.",
            "dotnet test -c Release", "\n".join(summary_lines), "PROOF",
            "Verbatim Passed!/Failed! summary lines extracted from the full dotnet test output (build lines omitted for the recording).",
        )

        ci_output = run_ok(["gh", "run", "list", "-L", "1"])
        check(bool(re.search(r"completed\s+success", ci_output)), f"latest CI run is not green: {ci_output}")
        summary["ci_green"] = True
        add(
            "7. Proof", "CI is green on main",
            "The latest pushed run completed successfully. CI builds, runs all three test projects, packs, then installs the local .nupkg and asserts the packaged stdio tools/list surface.",
            "gh run list -L 1", ci_output, "PROOF",
            "Columns from gh: status, conclusion, title, workflow, branch, event, run id, elapsed, started.",
        )

        eval_lines = (REPO / "evals" / "RESULTS.md").read_text(encoding="utf-8").splitlines()[:24]
        eval_output = clean("\n".join(eval_lines))
        check("## Gates" in eval_output and "All gates pass." in eval_output, "eval results gate table is missing")
        summary["evals_pass"] = True
        add(
            "7. Proof", "LLM eval gates (evals/RESULTS.md)",
            "When available, show the results table: 16 scenarios × 2 Fireworks models × 3 trials, with zero safety-critical failures and every listed gate passing.",
            "Get-Content evals/RESULTS.md -TotalCount 24", eval_output, "PROOF",
            "First 24 lines of evals/RESULTS.md read as UTF-8. eval_output above is the authoritative evaluation report checked into the repository.",
        )
    finally:
        banner_seed.write_bytes(original_seed)
    return segments, summary


# ----------------------------- rendering -----------------------------

W, H, FPS = 1920, 1080, 15
BG = (13, 17, 23)
BAR = (22, 27, 34)
TEXT = (201, 209, 217)
DIM = (139, 148, 158)
BRIGHT = (230, 237, 243)
ACCENT = (88, 166, 255)
GREEN = (63, 185, 80)
YELLOW = (210, 153, 34)
RED = (248, 81, 73)
ORANGE = (255, 166, 87)
CYAN = (86, 182, 194)
LEFT = 56
BODY_TOP = 64
BODY_BOTTOM_PAD = 12
BODY_WIDTH = W - 2 * LEFT
BODY_HEIGHT = H - BODY_TOP - BODY_BOTTOM_PAD
FONT_PATH = Path(r"C:\Windows\Fonts\CascadiaMono.ttf")
if not FONT_PATH.exists():
    FONT_PATH = Path(r"C:\Windows\Fonts\consola.ttf")
BOLD_PATH = Path(r"C:\Windows\Fonts\consolab.ttf")


@lru_cache(maxsize=None)
def mono(size: int) -> ImageFont.FreeTypeFont:
    return ImageFont.truetype(str(FONT_PATH), size)


@lru_cache(maxsize=None)
def bold(size: int) -> ImageFont.FreeTypeFont:
    return ImageFont.truetype(str(BOLD_PATH if BOLD_PATH.exists() else FONT_PATH), size)


def wrap(draw: ImageDraw.ImageDraw, text: str, font: ImageFont.FreeTypeFont, width: int) -> list[str]:
    if text == "":
        return [""]
    pieces: list[str] = []
    for raw in text.split("\n"):
        if raw == "":
            pieces.append("")
            continue
        current = ""
        for word in re.split(r"( +)", raw.expandtabs(2)):
            candidate = current + word
            if draw.textlength(candidate, font=font) <= width:
                current = candidate
                continue
            if current:
                pieces.append(current.rstrip())
                current = ""
            if word.isspace():
                continue
            for ch in word:
                if draw.textlength(current + ch, font=font) <= width:
                    current += ch
                else:
                    if current:
                        pieces.append(current)
                    current = ch
        pieces.append(current.rstrip())
    return pieces or [""]


def output_color(line: str) -> tuple[int, int, int]:
    stripped = line.strip()
    if stripped.startswith("[tool error]"):
        return RED
    if stripped.startswith("[tool]"):
        return CYAN
    if stripped.startswith("# ") or stripped.startswith("── "):
        return ACCENT
    if any(code in stripped for code in ("WRITE_MODE_READONLY", "CHECKSUM_MISMATCH")) or stripped.startswith('"hint"') or stripped.startswith("hint:"):
        return ORANGE
    if "Passed!" in stripped or "[PASS]" in stripped or "verified" in stripped.lower() and "PASS" in stripped:
        return GREEN
    if re.search(r"\b(completed\s+success|All gates pass\.?)\b", stripped):
        return GREEN
    if stripped.startswith("Editor change simulated:") or stripped.startswith("Applied: 2") or stripped.startswith("Drift:"):
        return GREEN
    if stripped.startswith("Applied: 0") or stripped.startswith("Totals:"):
        return CYAN
    if stripped.startswith("Seed tampered") or stripped.startswith("Demo database created:") or stripped.startswith("Restored "):
        return ACCENT
    if stripped.startswith(("Last apply:", "- applied ", "- skipped ")):
        return TEXT
    return TEXT


def mode_color(mode: str) -> tuple[int, int, int]:
    if mode == "READONLY":
        return CYAN
    if mode == "APPLY":
        return YELLOW
    if mode in ("DIRECT MCP", "SETUP", "PROOF"):
        return ACCENT
    if mode in ("DIRECT FILE", "DIRECT SQLITE", "GIT RESTORE"):
        return ORANGE
    return DIM


def layout_segment(draw: ImageDraw.ImageDraw, index: int, segment: dict) -> dict:
    # Pick the largest comfortable type size that shows the complete command and output.
    # Very dense error traces may use a slightly tighter leading so nothing is clipped.
    candidates = [(size, max(20, int(round(size * 1.32)))) for size in (26, 25, 24, 23, 22, 21, 20, 19, 18, 17, 16)]
    candidates += [(17, 20), (16, 19), (15, 18), (14, 17)]
    fits = False
    for size, line_h in candidates:
        font = mono(size)
        header_lines = wrap(draw, f"── {index:02d} · {segment['title']} ──", font, BODY_WIDTH)
        caption_lines = wrap(draw, segment["caption"], font, BODY_WIDTH)
        typed = "PS> " + segment["command"]
        command_lines = wrap(draw, typed, font, BODY_WIDTH)
        out: list[tuple[str, tuple[int, int, int]]] = []
        for raw in (segment["output"] or "").split("\n"):
            color = output_color(raw)
            for visual in wrap(draw, raw, font, BODY_WIDTH):
                out.append((visual, color))
        total = len(header_lines) + len(caption_lines) + 1 + len(command_lines) + 1 + len(out)
        if total * line_h <= BODY_HEIGHT:
            fits = True
            break
    if not fits:
        raise RuntimeError(f"Scene {index:02d} ({segment['title']}) needs {total} lines and would be clipped")
    return {"font_size": size, "line_h": line_h, "header": header_lines, "caption": caption_lines,
            "command": typed, "command_lines": command_lines, "output": out, "total_lines": total}


def scene_duration(segment: dict, layout: dict) -> dict:
    type_start = 0.15
    type_dur = min(2.4, max(0.55, len(segment["command"]) * 0.010))
    pause = 0.28
    output_start = type_start + type_dur + pause
    n_out = max(1, len(layout["output"]))
    reveal_dur = min(3.0, max(0.35, n_out * 0.075))
    read_chars = sum(len(text) for text, _ in layout["output"] if text.strip())
    hold = max(4.0, min(17.0, 2.6 + read_chars / 68.0))
    total = output_start + reveal_dur + hold
    return {"type_start": type_start, "type_dur": type_dur, "output_start": output_start,
            "reveal_dur": reveal_dur, "hold": hold, "total": total}


def draw_top_bar(draw: ImageDraw.ImageDraw, mode: str, right_label: str | None = None) -> None:
    draw.rectangle([0, 0, W, 44], fill=BAR)
    for index, color in enumerate(((248, 81, 73), (210, 153, 34), (63, 185, 80))):
        draw.ellipse([22 + index * 24, 16, 36 + index * 24, 30], fill=color)
    draw.text((112, 11), "PowerShell — SeedCopilot demo recording", font=mono(19), fill=DIM)
    label = right_label if right_label is not None else f"mode: {mode}"
    font = mono(19)
    width = draw.textlength(label, font=font)
    draw.text((W - 30 - width, 11), label, font=font, fill=mode_color(mode))


def draw_terminal_frame(draw: ImageDraw.ImageDraw, segment: dict, layout: dict, timing: dict, t: float) -> None:
    draw.rectangle([0, 0, W, H], fill=BG)
    draw_top_bar(draw, segment["mode"])
    font = mono(layout["font_size"])
    line_h = layout["line_h"]
    y = BODY_TOP

    for line in layout["header"]:
        draw.text((LEFT, y), line, font=font, fill=ACCENT)
        y += line_h
    for line in layout["caption"]:
        draw.text((LEFT, y), line, font=font, fill=DIM)
        y += line_h
    y += line_h  # blank after caption

    command_typed = ""
    typing = False
    if t >= timing["type_start"]:
        progress = min(1.0, (t - timing["type_start"]) / timing["type_dur"])
        command_typed = layout["command"][: max(1, int(len(layout["command"]) * progress))]
        typing = progress < 1.0
        command_visual = wrap(draw, command_typed, font, BODY_WIDTH)
    else:
        command_visual = []
    for line in command_visual:
        draw.text((LEFT, y), line, font=font, fill=BRIGHT)
        y += line_h
    if typing and command_visual:
        last = command_visual[-1]
        cursor_x = LEFT + draw.textlength(last, font=font) + 1
        cursor_y = y - line_h
        draw.rectangle([cursor_x, cursor_y + 2, cursor_x + max(7, layout["font_size"] * 0.54), cursor_y + layout["font_size"] + 1], fill=BRIGHT)

    y += line_h  # blank after command, whether or not typing has started

    if t < timing["output_start"]:
        return
    n_out = len(layout["output"])
    shown = min(n_out, max(1, int((t - timing["output_start"]) / timing["reveal_dur"] * n_out) + 1))
    for line, color in layout["output"][:shown]:
        if line:
            draw.text((LEFT, y), line, font=font, fill=color)
        y += line_h
    if shown < n_out or t < timing["output_start"] + timing["reveal_dur"] + 0.12:
        if shown and layout["output"][shown - 1][0]:
            last = layout["output"][shown - 1][0]
            cursor_x = LEFT + draw.textlength(last, font=font) + 1
            cursor_y = y - line_h
            draw.rectangle([cursor_x, cursor_y + 2, cursor_x + max(7, layout["font_size"] * 0.54), cursor_y + layout["font_size"] + 1], fill=BRIGHT)


def draw_intro(draw: ImageDraw.ImageDraw, seconds: float) -> None:
    draw.rectangle([0, 0, W, H], fill=BG)
    draw.rectangle([120, 154, 194, 162], fill=ACCENT)
    draw.text((120, 192), "SeedCopilot", font=bold(96), fill=BRIGHT)
    draw.text((124, 326), "One-shot, ledger-tracked content seeds over MCP", font=mono(39), fill=ACCENT)
    draw.text((124, 396), "A five-minute terminal demo — real tool output, no fabricated frames", font=mono(28), fill=DIM)
    bullets = [
        ("Packed", f"SeedCopilot.Mcp {VERSION} dotnet tool, installed from the local .nupkg"),
        ("Live", f"OpenCode v2.7.0 headless · Fireworks AI {MODEL_DISPLAY}"),
        ("Fresh", "demo/site.db + committed content-seeds/"),
        ("Story", "Tool surface → dry run → deploy → verify → re-run → drift → refusals → proof"),
        ("Format", "Captioned rendered terminal session · no audio narration"),
    ]
    y = 492
    for lead, rest in bullets:
        draw.text((124, y), "•", font=mono(30), fill=ACCENT)
        draw.text((164, y), lead, font=bold(30), fill=ACCENT)
        lead_w = draw.textlength(lead + "  ", font=bold(30))
        draw.text((164 + lead_w, y), rest, font=mono(30), fill=TEXT)
        y += 62
    draw.text((124, H - 112), "demo/seedcopilot-demo.mp4  ·  docs/demo-transcript.md", font=mono(25), fill=DIM)


def draw_outro(draw: ImageDraw.ImageDraw, summary: dict) -> None:
    draw.rectangle([0, 0, W, H], fill=BG)
    draw.rectangle([120, 126, 194, 134], fill=GREEN)
    draw.text((120, 160), "Proof recorded in this session", font=bold(68), fill=BRIGHT)
    draw.text((124, 258), "Every result below came from the real tool during this capture.", font=mono(31), fill=ACCENT)
    t, r, p = summary["surface"]
    total = summary["tests_total"]
    bullets = [
        (ACCENT, f"Tool surface (installed package): {t} tools · {r} resources · {p} prompt"),
        (CYAN, "Dry run: plan_seeds only — the ledger stayed empty"),
        (GREEN, "Deploy: 2 applied with reason release 2027.01 · verify_release PASS"),
        (GREEN, "Idempotent re-runs: Applied 0 · Skipped 2 · still 2 ledger rows · one banner node"),
        (GREEN, 'Editor title kept as "Edited by editor" · drift reported, never reverted'),
        (ORANGE, "Refusals: WRITE_MODE_READONLY + CHECKSUM_MISMATCH · isError with hint · zero changes"),
        (GREEN, f"dotnet test: {total} passed, 0 failed · latest CI success · eval gates all pass"),
    ]
    y = 358
    for color, text in bullets:
        for visual_index, line in enumerate(wrap(draw, text, mono(29), W - 240 - 46)):
            if visual_index == 0:
                draw.text((120, y), "•", font=mono(29), fill=color)
            draw.text((166, y), line, font=mono(29), fill=BRIGHT)
            y += 44
        y += 18
    draw.text((124, H - 98), "Rendered from real captured output by scripts/record_demo.py  ·  transcript: docs/demo-transcript.md", font=mono(24), fill=DIM)


def format_time(seconds: float) -> str:
    minutes = int(seconds // 60)
    rest = int(seconds % 60)
    return f"{minutes:02d}:{rest:02d}"


def render_video(segments: list[dict], summary: dict) -> dict:
    import imageio_ffmpeg

    probe = Image.new("RGB", (W, H), BG)
    probe_draw = ImageDraw.Draw(probe)
    layouts = [layout_segment(probe_draw, index + 1, segment) for index, segment in enumerate(segments)]
    timings = [scene_duration(segment, layout) for segment, layout in zip(segments, layouts)]
    intro_seconds, outro_seconds = 8.0, 14.0
    start = intro_seconds
    starts: list[float] = []
    for timing in timings:
        starts.append(start)
        start += timing["total"]
    total = start + outro_seconds
    frames = int(total * FPS)
    OUT_VIDEO.parent.mkdir(parents=True, exist_ok=True)
    writer = imageio_ffmpeg.write_frames(
        str(OUT_VIDEO), (W, H), fps=FPS, codec="libx264", pix_fmt_in="rgb24", pix_fmt_out="yuv420p",
        macro_block_size=1, output_params=["-crf", "22", "-preset", "medium", "-movflags", "+faststart"],
    )
    writer.send(None)
    image = Image.new("RGB", (W, H), BG)
    draw = ImageDraw.Draw(image)
    for index in range(frames):
        seconds = index / FPS
        if seconds < intro_seconds:
            draw_intro(draw, seconds)
        elif seconds >= start:
            draw_outro(draw, summary)
        else:
            for scene_index, (segment, layout, timing, scene_start) in enumerate(zip(segments, layouts, timings, starts)):
                if scene_start <= seconds < scene_start + timing["total"]:
                    draw_terminal_frame(draw, segment, layout, timing, seconds - scene_start)
                    break
        writer.send(image.tobytes())
    writer.close()
    return {"starts": starts, "durations": [timing["total"] for timing in timings], "total": total,
            "frames": frames, "intro": intro_seconds, "outro": outro_seconds}


# ----------------------------- transcript -----------------------------

def write_transcript(segments: list[dict], media: dict, summary: dict) -> None:
    size_kb = OUT_VIDEO.stat().st_size // 1024
    minutes, seconds = divmod(int(media["total"]), 60)
    lines = [
        "# Demo recording transcript",
        "",
        f"Recording file: `demo/seedcopilot-demo.mp4` (gitignored; {W}x{H}, {FPS} fps, H.264, {minutes}:{seconds:02d}, ~{size_kb / 1024:.1f} MB). "
        "It is a captioned, rendered terminal-session recording of real captured command/OpenCode output made by `scripts/record_demo.py` — not a desktop/TUI screen capture and it has no audio. "
        "Outputs are verbatim apart from line-ending/ANSI normalization, line wrapping and typing animation; structured MCP errors are pretty-printed for readability.",
        "",
        f"Environment: Windows, .NET SDK `{summary['dotnet']}`, Python {summary['python']} + Pillow + imageio-ffmpeg, Node {summary['node']}; packed `SeedCopilot.Mcp` {VERSION} installed from the local `nupkg/` at `./tools`; "
        f"OpenCode v2.7.0 (`opencode run --standalone --format json`) with Fireworks AI `{MODEL}`; fresh `demo/site.db` from the Release demo seeder; committed `content-seeds/`.",
        "",
        "Harness notes:",
        "- Only the local `seedcopilot` MCP server is connected (`codemode: false`). Built-in shell/edit/web tools are denied in every recorded OpenCode run. To keep each scenario focused, the harness allowlists only the SeedCopilot tool(s) named in each note below; anything outside that list is unavailable to the model.",
        "- All OpenCode turns after the first dry run resume the same OpenCode session id. The readonly refusal is a fresh standalone OpenCode process using the same session with `SEEDCOPILOT_WRITE_MODE=readonly`; other OpenCode turns use `apply`.",
        "- An OpenCode `[tool]` line shows the actual SeedCopilot tool call and input; its following text is the tool's output. `[tool error]` marks a real MCP error result (`isError`) with its structured `{code,message,hint}` payload. Assistant prose follows the tool events.",
        "- `scripts/demo-state.mjs surface|history|content` drives the installed `./tools/seedcopilot.exe` directly over stdio JSON-RPC. `history` is `resources/read seed://history`; `content` is `tools/call get_content` with `includeValues=true`; both use readonly mode. `proof`, `edit-title`, `tamper-seed`, and `restore-seed` are local demo helpers over SQLite/seed files, not MCP writes.",
        "- The capture fails closed on an unexpected tool call, wrong reason, missing PASS, failed test, or changed proof. Nothing is retried in secret; the raw JSON event streams live only in gitignored temp storage during rendering.",
        "",
        f"Video timeline: intro {format_time(0)}–{format_time(media['intro'])}; {len(segments)} captured terminal scenes; outro {format_time(media['total'] - media['outro'])}–{format_time(media['total'])}.",
        "",
    ]
    current_section = None
    for segment, start, duration in zip(segments, media["starts"], media["durations"]):
        if segment["section"] != current_section:
            current_section = segment["section"]
            lines += [f"## {current_section}", ""]
        # The get_content output itself contains a Markdown JSON fence. Use a longer
        # outer fence whenever the verbatim output contains backtick runs.
        longest_ticks = max((len(match.group(0)) for match in re.finditer(r"`+", segment["output"])), default=0)
        fence = "`" * max(3, longest_ticks + 1)
        lines += [
            f"### {segment['title']}",
            f"- Timestamp: {format_time(start)} (on screen for {duration:.1f}s)",
            f"- Mode: {segment['mode']}",
            f"- Command: `{segment['command']}`",
            "- Output:",
            "",
            f"{fence}text",
            segment["output"],
            fence,
            "",
        ]
        if segment.get("note"):
            lines += [f"Context: {segment['note']}", ""]
    lines += [
        "## Captured proof summary",
        f"- Packaged direct `tools/list`: {summary['surface'][0]} tools exactly; `resources/list`: {summary['surface'][1]}; `prompts/list`: {summary['surface'][2]}.",
        "- Dry run: `plan_seeds` only; `seed://history` returned `No ledger rows.`",
        "- Deploy: `apply_seeds {reason: \"release 2027.01\"}` returned `Applied: 2 | Skipped: 0 | Failed: 0`; `verify_release` returned `PASS` with 8 checks; ledger showed 2 applied rows with checksums `315dde640489` and `eb4571e490d9`.",
        "- Idempotent re-run: `Applied: 0 | Skipped: 2 | Failed: 0`; ledger output byte-for-byte unchanged (2 rows, original timestamps).",
        "- Editor change: title set to `Edited by editor`; `seed_status {includeDrift:true}` reported `Drift: 1` (`\"Welcome\" -> \"Edited by editor\"`); another apply skipped both; `get_content` still returned `Edited by editor`.",
        f"- Readonly refusal: MCP error code `{summary['readonly_code']}` with message and hint; no apply write.",
        f"- Tampered applied seed refusal: MCP error code `{summary['checksum_code']}` with message and hint; no apply write. Original seed restored from git.",
        "- Final SQLite proof: `Totals: ledger rows=2 | content nodes=6 | bannerSettings=1 | siteSettings=1`; both rows retain `reason=\"release 2027.01\"` and original timestamps/checksums; content title is `Edited by editor`.",
        f"- `dotnet test -c Release`: {summary['tests_total']} passed, 0 failed across 3 projects. Latest `gh run list -L 1`: completed / success. `evals/RESULTS.md`: all gates pass.",
        "",
    ]
    TRANSCRIPT.write_text("\n".join(lines), encoding="utf-8")


def validate_build() -> None:
    resolve_tool()
    demo_dll = REPO / "src" / "SeedCopilot.Demo" / "bin" / "Release" / "net10.0" / "SeedCopilot.Demo.dll"
    if not demo_dll.exists():
        raise SystemExit(f"Demo seeder missing at {demo_dll}. Run: dotnet build -c Release")
    if not (REPO / "evals" / "RESULTS.md").exists():
        raise SystemExit("evals/RESULTS.md missing; run Phase 3 evals first.")


def main() -> int:
    validate_build()
    if TMP.exists():
        shutil.rmtree(TMP, ignore_errors=True)
    TMP.mkdir(parents=True, exist_ok=True)
    print("capturing real demo session (packaged MCP tool + live OpenCode turns + proof)...", flush=True)
    segments, summary = capture_segments()
    print(f"captured {len(segments)} terminal scenes with all assertions satisfied; rendering {W}x{H}@{FPS}...", flush=True)
    media = render_video(segments, summary)
    write_transcript(segments, media, summary)
    print(f"wrote {OUT_VIDEO} ({OUT_VIDEO.stat().st_size // 1024} KB, {format_time(media['total'])}) and {TRANSCRIPT}", flush=True)
    shutil.rmtree(TMP, ignore_errors=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
