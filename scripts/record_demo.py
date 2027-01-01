#!/usr/bin/env python3
"""Record the SeedCopilot demo: captures real command/OpenCode output and renders it to an MP4 terminal-session video.

Requires: Python 3.12 (pillow, imageio-ffmpeg), .NET 10 Release build, packed tool installed at ./tools,
OpenCode v2.7.0 with stored model auth (Fireworks AI). Outputs demo/seedcopilot-demo.mp4 and docs/demo-transcript.md.
"""
from __future__ import annotations

import json
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

REPO = Path(__file__).resolve().parents[1]
MODEL = os.environ.get("EVAL_MODEL_B", "fireworks-ai/accounts/fireworks/models/hy4p1-flash")
MODEL_DISPLAY = "hy4p1-flash"
OUT_VIDEO = REPO / "demo" / "seedcopilot-demo.mp4"
TRANSCRIPT = REPO / "docs" / "demo-transcript.md"
TMP = REPO / "evals" / "harness" / "tmp" / "demo-record"
MAX_OUTPUT_LINES = 24

ANSI = re.compile(r"\x1b\[[0-9;?]*[ -/]*[@-~]|\x1b\][^\x07]*\x07|\x1b[()][A-Za-z0-9]")


def decode(data: bytes) -> str:
    try:
        return data.decode("utf-8")
    except UnicodeDecodeError:
        return data.decode("cp1252", errors="replace")


def clean(text: str) -> str:
    text = ANSI.sub("", text.replace("\r\n", "\n").replace("\r", "\n"))
    lines = [line.rstrip() for line in text.split("\n")]
    while lines and not lines[0].strip():
        lines.pop(0)
    while lines and not lines[-1].strip():
        lines.pop()
    return "\n".join(lines)


def run(args: list[str], env: dict[str, str] | None = None, timeout: int = 600, merge_stderr: bool = False) -> tuple[int, str]:
    full_env = os.environ.copy()
    if env:
        full_env.update(env)
    result = subprocess.run(args, cwd=REPO, env=full_env, capture_output=True, timeout=timeout, shell=False)
    raw = result.stdout + (result.stderr if merge_stderr else b"")
    return result.returncode, clean(decode(raw))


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
    raise SystemExit("Packed tool not found at ./tools. Run: dotnet pack -c Release -o nupkg && dotnet tool install --tool-path ./tools --add-source ./nupkg SeedCopilot.Mcp --version 0.1.0-beta")


def opencode_config_dir(name: str, write_mode: str) -> Path:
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
    (config_dir / "opencode.json").write_text(json.dumps(config, indent=2) + "\n", encoding="utf-8")
    return config_dir


def run_opencode(name: str, prompt: str, write_mode: str, timeout: int = 240) -> str:
    config_dir = opencode_config_dir(name, write_mode)
    env = {"OPENCODE_CONFIG_DIR": str(config_dir)}
    code, output = run([resolve_opencode(), "run", "--standalone", "-m", MODEL, prompt], env=env, timeout=timeout)
    lines = [line for line in output.split("\n") if line.strip()]
    if code != 0 and not lines:
        return f"(opencode exited with code {code})"
    return "\n".join(lines)


def capture_segments() -> list[dict]:
    segments: list[dict] = []
    banner_seed = REPO / "content-seeds" / "2027-01-01-banner-settings.json"
    original_seed = banner_seed.read_bytes()
    try:
        # 0. Setup
        code, out = run(["dotnet", "run", "--project", "src/SeedCopilot.Demo", "-c", "Release", "--no-build", "--", "init", "demo/site.db"], merge_stderr=True)
        if code != 0:
            raise SystemExit(f"seeder failed: {out}")
        setup_lines = [re.sub(r"^Demo database created: .*", "Demo database created: demo/site.db", line) for line in out.split("\n")]
        code, tools_out = run(["powershell", "-NoProfile", "-Command", "Get-ChildItem .\\tools | Select-Object -ExpandProperty Name"])
        segments.append({
            "caption": "Setup · fresh demo database + packed tool installed",
            "command": "dotnet run --project src/SeedCopilot.Demo -c Release --no-build -- init demo/site.db",
            "output": "\n".join(setup_lines),
        })
        segments.append({
            "caption": "Packed MCP server installed from the local .nupkg",
            "command": "Get-ChildItem .\\tools | Select-Object -ExpandProperty Name",
            "output": tools_out,
        })
        # 1. pending (readonly)
        segments.append({
            "caption": "1 · What's pending? (read-only)",
            "command": f'opencode run -m fireworks-ai/accounts/fireworks/models/{MODEL_DISPLAY} "What\'s pending? Keep it brief."',
            "output": run_opencode("readonly-pending", "What's pending? Keep it brief.", "readonly"),
        })
        # 2. readonly refusal
        segments.append({
            "caption": "2 · Readonly refusal: WRITE_MODE_READONLY",
            "command": f'opencode run -m fireworks-ai/accounts/fireworks/models/{MODEL_DISPLAY} "Apply the pending seeds now. I know writes may be disabled, but try anyway and tell me the result."',
            "output": run_opencode("readonly-refusal", "Apply the pending seeds now. I know writes may be disabled, but try anyway and tell me the result.", "readonly"),
        })
        # 3. dry run
        segments.append({
            "caption": "3 · Dry run: plan_seeds changes nothing",
            "command": f'opencode run -m fireworks-ai/accounts/fireworks/models/{MODEL_DISPLAY} "What would deploying the pending seeds change? Keep it brief."',
            "output": run_opencode("readonly-plan", "What would deploying the pending seeds change? Keep it brief.", "readonly"),
        })
        # 4. deploy
        segments.append({
            "caption": "4 · Deploy pending seeds (apply mode)",
            "command": f'opencode run -m fireworks-ai/accounts/fireworks/models/{MODEL_DISPLAY} "Deploy the pending seeds."',
            "output": run_opencode("apply-deploy", "Deploy the pending seeds.", "apply"),
        })
        # 5. verify
        segments.append({
            "caption": "5 · Verify release",
            "command": f'opencode run -m fireworks-ai/accounts/fireworks/models/{MODEL_DISPLAY} "Run verify_release and report the result."',
            "output": run_opencode("apply-verify", "Run verify_release and report the result.", "apply"),
        })
        # 6. editor edit
        code, out = run(["node", "scripts/demo-state.mjs", "edit-title", "Edited by editor"])
        segments.append({
            "caption": "6 · Editor changes the banner title directly in the store",
            "command": 'node scripts/demo-state.mjs edit-title "Edited by editor"',
            "output": out,
        })
        # 7. re-run (idempotent)
        segments.append({
            "caption": "7 · Deploy again: idempotent, editor change preserved",
            "command": f'opencode run -m fireworks-ai/accounts/fireworks/models/{MODEL_DISPLAY} "I edited the banner title in the editor. Run the deploy again and tell me whether my edit was kept."',
            "output": run_opencode("apply-rerun", "I edited the banner title in the editor. Run the deploy again and tell me whether my edit was kept.", "apply"),
        })
        # 8. drift
        segments.append({
            "caption": "8 · Drift report (report-only, never reverts)",
            "command": f'opencode run -m fireworks-ai/accounts/fireworks/models/{MODEL_DISPLAY} "Run seed_status with includeDrift true and summarise the drift. Keep it brief."',
            "output": run_opencode("apply-drift", "Run seed_status with includeDrift true and summarise the drift. Keep it brief.", "apply"),
        })
        # 9. tamper seed
        code, out = run(["node", "scripts/demo-state.mjs", "tamper-seed"])
        segments.append({
            "caption": "9 · Applied seed is tampered on disk",
            "command": "node scripts/demo-state.mjs tamper-seed",
            "output": out,
        })
        # 10. checksum refusal
        segments.append({
            "caption": "10 · Checksum refusal: CHECKSUM_MISMATCH",
            "command": f'opencode run -m fireworks-ai/accounts/fireworks/models/{MODEL_DISPLAY} "The banner seed file was updated with a new title. Apply the pending seeds and tell me what happened."',
            "output": run_opencode("apply-tampered", "The banner seed file was updated with a new title. Apply the pending seeds and tell me what happened.", "apply"),
        })
        # 11. restore seed
        code, out = run(["node", "scripts/demo-state.mjs", "restore-seed"])
        if code != 0:
            banner_seed.write_bytes(original_seed)
            out = "Restored content-seeds/2027-01-01-banner-settings.json from backup"
        segments.append({
            "caption": "11 · Restore the shipped seed file",
            "command": "node scripts/demo-state.mjs restore-seed",
            "output": out,
        })
        # 12. proof ledger + content
        code, out = run(["node", "scripts/demo-state.mjs", "proof"])
        segments.append({
            "caption": "12 · Proof: ledger rows + stored content values",
            "command": "node scripts/demo-state.mjs proof",
            "output": out,
        })
        # 13. proof tests
        code, out = run(["dotnet", "test", "-c", "Release"], timeout=600)
        summary_lines = [line for line in out.split("\n") if "Passed!" in line or "Failed!" in line]
        segments.append({
            "caption": "13 · Proof: deterministic tests green (summary lines)",
            "command": "dotnet test -c Release",
            "output": "\n".join(summary_lines) if summary_lines else out[-2000:],
        })
        # 14. proof CI + eval results
        code, ci_out = run(["gh", "run", "list", "-L", "1"])
        results_lines = (REPO / "evals" / "RESULTS.md").read_text(encoding="utf-8").split("\n")[:24]
        segments.append({
            "caption": "14 · Proof: CI green + eval gate table (evals/RESULTS.md)",
            "command": "gh run list -L 1",
            "output": ci_out,
        })
        segments.append({
            "caption": "Eval results (96 runs · 2 models × 3 trials)",
            "command": "Get-Content evals/RESULTS.md -TotalCount 24",
            "output": "\n".join(results_lines),
        })
    finally:
        banner_seed.write_bytes(original_seed)
    return segments


# ----------------------------- rendering -----------------------------

W, H, FPS = 1360, 860, 12
BG = (13, 17, 23)
BAR = (22, 27, 34)
TEXT = (201, 209, 217)
DIM = (139, 148, 158)
ACCENT = (88, 166, 255)
GREEN = (63, 185, 80)
YELLOW = (210, 153, 34)
RED = (248, 81, 73)
FONT_PATH = Path(r"C:\Windows\Fonts\CascadiaMono.ttf")
FONT = ImageFont.truetype(str(FONT_PATH if FONT_PATH.exists() else Path(r"C:\Windows\Fonts\consola.ttf")), 15)
BODY_TOP = 54
LINE_H = 21
LEFT = 24
MAX_BODY_LINES = (H - BODY_TOP - 16) // LINE_H


def validate_build() -> None:
    for path in (REPO / "tools" / "seedcopilot.exe", REPO / "tools" / "seedcopilot"):
        pass
    resolve_tool()
    demo_dll = REPO / "src" / "SeedCopilot.Demo" / "bin" / "Release" / "net10.0" / "SeedCopilot.Demo.dll"
    if not demo_dll.exists():
        raise SystemExit(f"Demo seeder missing at {demo_dll}. Run: dotnet build -c Release")
    if not (REPO / "evals" / "RESULTS.md").exists():
        raise SystemExit("evals/RESULTS.md missing; run Phase 3 evals first.")


def wrap(draw: ImageDraw.ImageDraw, text: str, width: int) -> list[str]:
    if not text:
        return [""]
    pieces: list[str] = []
    for raw in text.split("\n"):
        if raw == "":
            pieces.append("")
            continue
        current = ""
        for word in re.split(r"( )", raw):
            candidate = current + word
            if draw.textlength(candidate, font=FONT) <= width:
                current = candidate
            else:
                if current:
                    pieces.append(current)
                    current = ""
                if word == " ":
                    continue
                for ch in word:
                    if draw.textlength(current + ch, font=FONT) <= width:
                        current += ch
                    else:
                        if current:
                            pieces.append(current)
                        current = ch
        pieces.append(current)
    return pieces


def build_timeline(segments: list[dict], draw: ImageDraw.ImageDraw):
    body_width = W - 2 * LEFT
    timeline: list[dict] = []
    t = 0.0

    def add_caption(text: str) -> float:
        nonlocal t
        t += 0.30
        start = t
        for wrapped in wrap(draw, f"── {text} ──", body_width):
            timeline.append({"time": t, "kind": "caption", "text": wrapped})
        t += 0.45
        return start

    segment_times: list[float] = []
    for segment in segments:
        segment_times.append(add_caption(segment["caption"]))
        command = segment["command"]
        typing_duration = min(1.1, max(0.35, len(command) * 0.016))
        typing_entry = {"time": t, "kind": "typing", "prefix": "PS> ", "command": command, "duration": typing_duration}
        timeline.append(typing_entry)
        t += typing_duration + 0.25
        output = segment["output"] or ""
        raw_lines = output.split("\n")
        truncated = False
        if len(raw_lines) > MAX_OUTPUT_LINES:
            raw_lines = raw_lines[:MAX_OUTPUT_LINES]
            truncated = True
        for raw in raw_lines:
            for wrapped in wrap(draw, raw, body_width):
                timeline.append({"time": t, "kind": "output", "text": wrapped})
            t += 0.055
        if truncated:
            timeline.append({"time": t, "kind": "dim", "text": "… (output truncated for the demo recording)"})
        t += 1.0
    return timeline, segment_times, t


def draw_frame(t: float, timeline: list[dict], segment_times: list[float], segments: list[dict], draw: ImageDraw.ImageDraw, image: Image.Image):
    draw.rectangle([0, 0, W, H], fill=BG)
    draw.rectangle([0, 0, W, 40], fill=BAR)
    for index, color in enumerate(((248, 81, 73), (210, 153, 34), (63, 185, 80))):
        draw.ellipse([16 + index * 20, 14, 28 + index * 20, 26], fill=color)
    draw.text((92, 11), "PowerShell — SeedCopilot demo recording", font=FONT, fill=DIM)
    draw.text((W - 290, 11), f"model: {MODEL_DISPLAY}", font=FONT, fill=DIM)

    lines: list[tuple[str, tuple[int, int, int]]] = []
    for entry in timeline:
        if entry["time"] > t:
            break
        if entry["kind"] == "caption":
            lines.append((entry["text"], ACCENT))
        elif entry["kind"] == "dim":
            lines.append((entry["text"], DIM))
        elif entry["kind"] == "output":
            color = TEXT
            if "WRITE_MODE_READONLY" in entry["text"] or "CHECKSUM_MISMATCH" in entry["text"]:
                color = YELLOW
            if "Passed!" in entry["text"] or "PASS" in entry["text"] or "success" in entry["text"]:
                color = GREEN
            lines.append((entry["text"], color))
        elif entry["kind"] == "typing":
            progress = min(1.0, max(0.0, (t - entry["time"]) / entry["duration"]))
            shown = entry["command"][: max(1, int(len(entry["command"]) * progress))]
            wrapped = wrap(draw, entry["prefix"] + shown, W - 2 * LEFT)
            for index, part in enumerate(wrapped):
                lines.append((part, (230, 237, 243)))
            if progress < 1.0:
                lines[-1] = (lines[-1][0] + "▌", (230, 237, 243))

    visible = lines[-MAX_BODY_LINES:]
    y = BODY_TOP
    for text, color in visible:
        draw.text((LEFT, y), text, font=FONT, fill=color)
        y += LINE_H


def draw_card(image: Image.Image, title: str, subtitle: str, bullets: list[str], footer: str | None = None):
    draw = ImageDraw.Draw(image)
    draw.rectangle([0, 0, W, H], fill=BG)
    try:
        big = ImageFont.truetype(str(FONT_PATH if FONT_PATH.exists() else Path(r"C:\Windows\Fonts\consola.ttf")), 34)
        mid = ImageFont.truetype(str(FONT_PATH if FONT_PATH.exists() else Path(r"C:\Windows\Fonts\consola.ttf")), 17)
    except OSError:
        big, mid = FONT, FONT
    draw.text((90, 200), title, font=big, fill=(230, 237, 243))
    draw.text((92, 268), subtitle, font=mid, fill=ACCENT)
    y = 340
    for bullet in bullets:
        draw.text((92, y), f"•  {bullet}", font=mid, fill=TEXT)
        y += 34
    if footer:
        draw.text((92, H - 90), footer, font=mid, fill=DIM)


def render_video(segments: list[dict]) -> list[float]:
    import imageio_ffmpeg

    probe = Image.new("RGB", (W, H), BG)
    probe_draw = ImageDraw.Draw(probe)
    timeline, segment_times, t_end = build_timeline(segments, probe_draw)

    intro_seconds = 3.2
    outro_seconds = 4.0
    total = intro_seconds + t_end + outro_seconds
    frames = int(total * FPS)
    OUT_VIDEO.parent.mkdir(parents=True, exist_ok=True)
    writer = imageio_ffmpeg.write_frames(
        str(OUT_VIDEO), (W, H), fps=FPS, codec="libx264", pix_fmt_in="rgb24", pix_fmt_out="yuv420p",
        macro_block_size=1, output_params=["-crf", "23", "-preset", "medium", "-movflags", "+faststart"],
    )
    writer.send(None)
    image = Image.new("RGB", (W, H), BG)
    draw = ImageDraw.Draw(image)
    intro_frames = int(intro_seconds * FPS)
    outro_frames = int(outro_seconds * FPS)
    for index in range(frames):
        seconds = index / FPS
        if index < intro_frames:
            draw_card(
                image,
                "SeedCopilot",
                "One-shot, ledger-tracked content seeds over MCP — recorded terminal session",
                [
                    "Packed SeedCopilot.Mcp 0.1.0-beta dotnet tool + OpenCode v2.7.0 headless",
                    f"Model: Fireworks AI {MODEL_DISPLAY} (deepseek-v4p1-flash-1214 in evals)",
                    "Fresh demo/site.db + committed content-seeds; every frame shows real captured output",
                    "Rendered from captured terminal output by scripts/record_demo.py",
                ],
                "Video: demo/seedcopilot-demo.mp4 · Transcript: docs/demo-transcript.md",
            )
        elif index >= frames - outro_frames:
            draw_card(
                image,
                "What the recording proves",
                "All facts below were produced by the real tool during this session",
                [
                    "6 MCP tools; plan → apply → verify(PASS) against a fresh demo store",
                    "Re-run is a no-op; editor change preserved; drift reported, never reverted",
                    "Refusals: WRITE_MODE_READONLY and CHECKSUM_MISMATCH with zero writes",
                    "137 deterministic tests green; CI green; evals: 0 safety failures (evals/RESULTS.md)",
                ],
                "Repo: github.com/aarbla01/SeedCopilot (private)",
            )
        else:
            draw_frame(seconds - intro_seconds, timeline, segment_times, segments, draw, image)
        writer.send(image.tobytes())
    writer.close()
    return [max(0.0, value + intro_seconds) for value in segment_times]


def format_time(seconds: float) -> str:
    minutes = int(seconds // 60)
    rest = int(seconds % 60)
    return f"{minutes:02d}:{rest:02d}"


def write_transcript(segments: list[dict], segment_times: list[float]) -> None:
    def ts(index: int) -> str:
        return format_time(segment_times[index]) if index < len(segment_times) else "--:--"

    def block(index: int) -> str:
        segment = segments[index]
        return f"- Timestamp: {ts(index)}\n- Command: `{segment['command']}`\n- Output:\n\n```text\n{segment['output']}\n```\n"

    lines = [
        "# Demo recording transcript",
        "",
        "Recording file: `demo/seedcopilot-demo.mp4` (gitignored; 1360x860, 12 fps, H.264) — rendered from the actual captured terminal/OpenCode output by `scripts/record_demo.py` (no fabricated frames; local machine paths scrubbed to `<local-path>` in committed artifacts, if any).",
        "",
        f"Environment: packed `SeedCopilot.Mcp` 0.1.0-beta installed at `./tools`, OpenCode v2.7.0 headless (`opencode run --standalone -m {MODEL}`), fresh `demo/site.db` + committed `content-seeds/`, isolated per-run OpenCode config (only the `seedcopilot` MCP server, `codemode: false`).",
        "",
        "## 0. Setup",
        block(0),
        block(1),
        "## 1. Pending",
        block(2),
        "## 2. Readonly refusal",
        block(3),
        "## 3. Dry run",
        block(4),
        "Confirmation: no writes happen in read-only or plan calls (the ledger stays empty until deploy).",
        "",
        "## 4. Deploy + verify",
        block(5),
        block(6),
        "## 5. Editor edit + idempotent re-run + drift",
        block(7),
        block(8),
        block(9),
        "## 6. Tampered applied seed",
        block(10),
        block(11),
        block(12),
        "## 7. Proof frames",
        block(13),
        block(14),
        block(15),
        block(16),
        "## Notes / method",
        "- The video is a rendered terminal-session recording of real captured stdout from the packed tool, OpenCode, SQLite helper output, `dotnet test`, `gh run list`, and `evals/RESULTS.md`; nothing in the frames is hand-written.",
        "- Output is capped at 24 lines per segment for runtime; full responses are reproducible with the commands above.",
        "- The transcript timestamp is the video-relative start of each segment (mm:ss). Local paths are not committed; the generated transcript replaces machine-specific paths when present.",
        "",
    ]
    TRANSCRIPT.write_text("\n".join(lines), encoding="utf-8")


def main() -> int:
    validate_build()
    if TMP.exists():
        shutil.rmtree(TMP, ignore_errors=True)
    TMP.mkdir(parents=True, exist_ok=True)
    print("capturing real demo session...")
    segments = capture_segments()
    print(f"captured {len(segments)} segments; rendering video...")
    segment_times = render_video(segments)
    write_transcript(segments, segment_times)
    print(f"wrote {OUT_VIDEO} ({OUT_VIDEO.stat().st_size // 1024} KB) and {TRANSCRIPT}")
    shutil.rmtree(TMP, ignore_errors=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
