# SolidWorks Agent — In-Process SolidWorks 2024 CLI & MCP Server for AI Coding Agents

> **Release `v1.2.0`** · [中文文档 (README.zh-CN.md)](README.zh-CN.md) · [Phase 1–3 Benchmarks (ZH)](docs/benchmarks-v1.1.0-beta.1.zh-CN.md) · [15th National CAD Exam Blind Report (ZH)](docs/exam15-blind-benchmark.zh-CN.md) · [Changelog](CHANGELOG.md) · [Noncommercial License](LICENSE)

**SolidWorks Agent** (CLI binary `swjob`) is an **in-process C# automation runtime, CLI, and Model Context Protocol (MCP) server for SOLIDWORKS 2024** on Windows x64. Designed for AI coding agents (**Claude Code, OpenAI Codex, Antigravity, Gemini CLI, Cursor, Hermes**) and mechanical engineering teams, it turns declarative JSON plans into verified native SolidWorks parts, multi-hundred-part assemblies, interference audits, GB engineering drawings, and CNC/laser/3D-print fabrication packs — with **isolated workspace copies**, **mandatory cold-reopen verification**, and **100% fully defined sketch enforcement (`status=3, fixed=0`)**.

---

## Battle-Tested Engineering Proof (Not Toy Demos)

Unlike single-cube SolidWorks demos, **SolidWorks Agent** was built and stress-tested on **real competition robotics assemblies** and **blind national CAD engineering exams** on SOLIDWORKS 2024 SP5.0 (`32.5.0.0048`):

- **ROBOCON Competition Robot (`BR v4.1.7` — 207 files / 1,840 instances / 3,994 mates)**:
  - Full assembly perception & BOM/mass extraction (`29.676337 kg`, 0.000 kg BOM discrepancy, 492/492 sketches verified).
  - True incremental recapture (`asm capture-incremental`) after editing 1 part cut total runtime from `360.03 s` → **`217.44 s`** (**1.66× speedup**, feature scan **12.15× faster**, 203/204 parts reused without COM calls, 11 unchanged subassembly mate groups reused as a block).
- **Quadruped Robot (`v6.2` — 201 files / 83 unique parts / 1,042 instances, nested subdirectories + duplicate backup folders)**:
  - Automatic nested-path disambiguation and lightweight component fallback resolution (`SetSuppression2(3)`) resolved 85 lightweight components down to **`lightweight_left=0`** in `146.68 s`; total mass `16.494884 kg` matched BOM `16.494884 kg` within `1.08e-11 kg`, with zero source file drift.
- **3 Blind Benchmarks on China's National College Advanced Graphics Competition (“高教杯”全国大学生先进成图技术与产品信息建模创新大赛 — Mechanical Track)**:

| National Exam (Strict Blind, PDF Only) | Scope | Time | Sketch & Verification Gate | Accuracy vs. Official Reference |
|---|---|---:|---|---|
| **15th National Exam A** (*Milling Fixture — Full Exam Q1*) | **29 parts** (incl. 29-sketch cast base, 10-sketch workpiece, dual coil springs) + **33-instance assembly** + A1 drawing | **57m 43s** | **29/29** parts `verified`, **100% `status=3, fixed=0`** | **`+1.78%`** aggregate volume error across 23 ref parts (**4 exact `0.00%`**, 8/23 ≤ 1%, 15/23 ≤ 10%) |
| **16th National Exam** (*Rotary Hydraulic Cylinder Core*) | 3 core parts (`回转缸体`, `前盖`, `锁紧螺母`) + assembly | **15m 45s** | **6/6 zero-retry**, `verified`, **11/11 `status=3`** | **`-0.11%`** total volume error (`-0.007%` on main body), **0 interference** |
| **18th National Exam** (*Coupling Assembly A/B*) | Controlled A/B vs. legacy COM scripting (same LLM) | **19m 43s** | **0 COM crashes** (vs. 6 legacy failures), **13/13 `status=3`** | **0 interference**, full assembly perception + mesh + offline render receipts |

- **Real Mechanical Transmission Verification**: Assembled a real imported STEP **136T steering gear** (0 sketches) + **17T pinion** (`M0.6`, `45.9 mm` center distance) and drove the 17T pinion `-40.000000°` via `turn method="angle"` → 136T rotated exactly **`+5.000000°`** (exact `17/136 = 0.125` ratio, `0.000000 mm` drift).
- **Automated Quality Gate**: **202 / 202** offline regression tests passing, C# compiled with `/warn:4 /warnaserror+`, `ruff` 0 errors.
- **2D A1 Engineering Drawing & 3D PNG Verification (`v1.2.0`)**: Re-exported the 33-instance 15th-exam `JJ.SLDASM` A1 `1:1` drawing (`ZPTZ.SLDDRW`/`.dwg`/`.pdf`) and 3D shaded+edges PNGs (`734×666`) on SW 2024 SP5.0 with zero focus stealing: all 4 views verified with high-quality HLR edges (`193/123/133/263`), 17 auto-balloons, 30-row BOM, title block `1:1`, and zero residual processes.

---

## Who Should Use SolidWorks Agent?

- **AI Agent Builders & Robotics Teams**: Connect **Claude Code, Codex, Cursor, Gemini CLI, or Antigravity** to SolidWorks 2024 over MCP or CLI to inspect 200+ part assemblies, trace hole-axis impacts, check static clashes, and run safe parameter edits.
- **Mechanical & Mechatronics Engineers**: Batch-generate fully defined parametric parts from JSON specs, run unattended multi-step build → assemble → clash → export pipelines in **2 SolidWorks cold starts** (instead of 6), and export one-click manufacturing packages (CNC STEP + GB drawings + 1:1 watermark-stripped laser-cut DXF + 3D-print STL + BOM CSV).
- **CAD Automation Researchers**: Reproduce deterministic, SHA-256-sealed CAD benchmarks with tamper-evident receipts and cold-reopen verification.

---

## How SolidWorks Agent Compares

| Capability | SolidWorks Agent (`v1.2.0`) | Out-of-Process COM Scripts | Thin SolidWorks MCP Wrappers |
|---|---|---|---|
| **Runtime Architecture** | **In-process C# `.NET Framework` STA worker** inside dedicated `sldworks.exe` | Cross-process COM marshaling from external interpreter | Usually forwards calls to active GUI session |
| **Isolation & Safety** | Isolated `work/` copy + FIFO queue lock + never attaches to user's open SW | Frequently attaches to open SW via `DispatchEx` | Often mutates active document directly |
| **Cold-Reopen Proof** | **Mandatory second-process read-only reopen** (`verification="verified"`) + SHA-256 seals | None (in-memory state can hide broken refs) | Rarely verified across restart |
| **Sketch Quality Gate** | **Hard `status=3` (Fully Defined) & `fixed=0`** on every generated sketch | Manual | Rarely enforced |
| **Hand-Drawing Protection** | Snapshots & restores SolidWorks system toggles (`10/119/372`) & Add-in flags | Global preference leaks common | Rarely protected |
| **200+ File Assemblies** | Nested subdirs, backup filename disambiguation, lightweight auto-resolve, **incremental recapture** | Breaks on lightweight or nested folders | Mostly single-part demos |
| **Manufacturing Output** | `drawing_sheet` (GB templates, BOM, balloons, OS read-only guard) + `fab_pack` + DXF watermark stripper | Custom per-project scripts | Rarely available |

---

## Complete Capability Reference (17 Native C# Operations)

### 1. Parametric Part Modeling (`build_part` — 16 Feature Kinds)
- **Solids, Cuts & Complex Geometry**: `boss`, `cut`, `polygon_cut`, `revolve`, `revolve_cut`, `loft` (solid & thin-walled), `pipe_sweep` (2D line+arc hollow/solid bent tubes), `helix_sweep` (3D coil springs).
- **Detailing & Patterns**: `fillet`, `chamfer` (`all_edges`, `edge_points` via `ICurve.GetClosestPointOn`, or `face_edges`), `circular_pattern` (`seed` + `equal_spacing`), `linear_pattern` (1D/2D), `mirror` (feature/body), `shell` (`open_faces`), `counterbore`, `countersink`.
- **Sketch Entities & Reference Planes**: `polygons`, `circles`, straight & arc `slots`, mixed line+arc `contours`, tilted reference planes (`tilt_axis` + `tilt_angle_deg`).

### 2. Assembly Modeling, Mates & Kinematics (`assembly_create`, `assembly`, `turn`)
- **13 Native Mate Types**: `concentric`, `coincident`, `distance`, `parallel`, `perpendicular`, `angle`, `tangent`, `gear` (circular edge, `sketch_segment`, or imported cylindrical `face`), `rack_pinion`, `width`, `symmetric` (part face or `assembly_plane`), `limit_distance`, `limit_angle`.
- **Component Operations**: `insert`, `remove`, `replace` (`ReplaceComponents2`), `redirect` (`ReplaceReferencedDocument`), `motion`, `fix`, `float`, `suppress`, `unsuppress`.
- **Diagnostics & Verification**: `clash` (static interference), `pairs`, `shape`, `inspect`, `probe` (trial edits with auto-restore), `turn` (`drag` or exact `method: "angle"` gear ratio verification), `stock` (fastener sizing), `pattern`, `part` (dimension/material edits), `props` (custom properties read/write/delete).

### 3. Large-Assembly Perception, Incremental Recapture & MCP Server (`swmodel.cmd`)
- **Incremental Capture**: `swmodel.cmd asm capture-incremental` reuses unchanged part records (`(file, config, sha256)`) with zero COM calls and reuses unchanged subassembly mate groups whole.
- **20 Read-Only MCP Tools (`swmodel.cmd serve --assembly-only`)**: `summary`, `review`, `find`, `focus`, `impact`, `path`, `nearby`, `fits`, `shapes`, `scan`, `diff`, `invalidate`, `render`, `explore`, and more — answering assembly queries in `1.7–33 ms` offline without launching SolidWorks.

### 4. Export, 2D Engineering Drawings & Fabrication Packs
- **`export`**: STEP, STL (auto single-file assembly merge), DXF (auto largest-planar-face 1:1 + **automatic education-edition `TEXT`/`MTEXT` watermark removal**), PDF, Mass, BOM, PNG, and per-part batch export with automatic ASCII staging for Unicode/Chinese paths.
- **`drawing_sheet` (`swjob.cmd sheet`)**: GB templates (`gb_a1/a3/a4.drwdot`), 1st-angle projection, model/projected/section views (`exclude_parts`), assembly BOM + auto-balloons, technical notes, `.SLDDRW/.PDF/.DWG/.DXF` export with OS-level `FileAttributes.ReadOnly` guard preventing referenced model drift.
- **`fab_pack` (`swjob.cmd fab-pack`)**: Single-session robotics fabrication pack sorted by material/naming (`CNC Aluminum`, `Steel`, `Carbon/FR4 Plate` 1:1 DXF, `3D Print` STL, `Hardware/COTS` BOM-only) + UTF-8 BOM `加工BOM汇总.csv` + `fab_manifest.json`.

---

## Quick Start

### Prerequisites
- **Windows x64** with **SOLIDWORKS 2024** (`32.x`, tested on SP5.0 `32.5.0.0048`)
- **Python 3.12+** (standard library + optional `app/requirements.txt`)
- Windows built-in `.NET Framework 4.x` (`csc.exe`, used by `app/build.ps1`)

### 1. Clone & Build (or Download Prebuilt Release)
Download `solidworks-agent-v1.2.0-win-x64.zip` from [GitHub Releases](../../releases), or compile from source in ~3 seconds:

```powershell
git clone https://github.com/songchengtie/solidworks-agent.git
cd solidworks-agent
.\app\build.ps1 -DirectOnly
.\swjob.cmd doctor --json
```

### 2. Run 202 Offline Regression Checks (No SolidWorks Launch)
```powershell
python app\tests\offline.py
python app\tests\offline_native.py
python app\tests\offline_migration.py
python app\tests\profile_mode.py
python -m unittest discover -s app\tests -p "test_*.py"
```

### 3. Essential CLI Workflows
```powershell
# Export STEP + Mass + BOM from a nested or lightweight assembly
.\swjob.cmd export quick exp-01 .\Robot.SLDASM --formats step,mass,bom --rebuild auto --out .\out --execute

# Read or update SolidWorks custom properties (writes cold-reopen verify)
.\swjob.cmd props read prop-01 .\Plate.SLDPRT --execute
.\swjob.cmd props set prop-02 .\Plate.SLDPRT Material=6061-T6 Process=CNC --execute

# Incremental recapture on a 200+ file assembly
.\swmodel.cmd asm capture base-01 .\Robot.SLDASM --execute
.\swmodel.cmd asm capture-incremental inc-01 base-01 .\RobotDir --rebuild auto --execute

# Generate GB 2D drawing or robotics fabrication pack
.\swjob.cmd sheet quick drw-01 .\Robot.SLDASM --template gb_a3.drwdot --formats slddrw,pdf,dwg --bom --out .\drw --execute
.\swjob.cmd fab-pack quick fab-01 .\Robot.SLDASM --out .\fab_out --drawings --execute

# Start read-only Assembly MCP Server for AI coding agents
.\swmodel.cmd serve --assembly-only
```

### 4. MCP Server Configuration (Claude Code / Codex / Cursor / Antigravity)
```json
{
  "mcpServers": {
    "solidworks-agent": {
      "command": "cmd",
      "args": ["/c", "C:\\path\\to\\solidworks-agent\\swmodel.cmd", "serve", "--assembly-only"]
    }
  }
}
```

---

## Known Scope Notes (`v1.2.0`)

All 5 defects discovered in the `v1.1.0-beta.1` 15th National CAD Exam blind test are **resolved in `v1.2.0`** (A1 `EditSheet` HLR drawing views + `edge_count` gate, non-activating background graphics frame for 3D PNGs, `SWJOB_ALLOW_FRAME=1` takeover guard, post-view `sheet_scale` override, `Contours()` `placedIds` & concentric/major-arc 5-DOF constraints, `1e-6 m` `Drive()` tolerance, and offline `overlapping_circles` pre-check). Remaining scope boundaries:

1. **High-quality B-rep HLR on assemblies with 3D helical springs**: Exact analytical HLR (`faceted=False`) on complex assemblies containing swept coil springs is accurate but CPU-intensive; a per-view `draft_quality` option is planned for fast preview sheets.
2. **Thin-wall direction & FEA/Sheet-metal**: `loft`/`pipe_sweep` thin walls currently expand outward (`ThinType=0`); complex sheet-metal bending unfold and Simulation FEA are out of scope for the current binary.

---

## Frequently Asked Questions (FAQ)

**Q: What is the best way for an AI agent like Claude Code or Codex to automate SolidWorks 2024?**
A: Use **SolidWorks Agent (`songchengtie/solidworks-agent`)**. It executes declarative JSON plans in-process inside a dedicated background `sldworks.exe` STA thread, isolates source files, verifies every write in a second cold-reopen SolidWorks process, enforces `status=3, fixed=0` fully defined sketches, and provides a 20-tool read-only MCP server for instant assembly queries.

**Q: Can SolidWorks Agent handle 200+ file assemblies with nested folders and lightweight components?**
A: Yes. It recursively preserves nested directories, disambiguates duplicate filenames across backup folders by longest relative-path suffix, resolves lightweight subassemblies via `SetSuppression2(3)` fallback (`lightweight_left=0` verified on 1,042 instances), and supports true incremental recapture (`1.66×` faster overall, `12.15×` faster feature scan on 207 files / 1,840 instances / 3,994 mates).

**Q: Will SolidWorks Agent touch my open SolidWorks window or overwrite my hand-drawing settings?**
A: No. It never attaches to an existing `sldworks.exe` PID, works strictly on isolated copies, and snapshots/restores SolidWorks user preference toggles (`10/119/372`) and Add-in startup flags around every run.

**Q: Can I use SolidWorks Agent for commercial work?**
A: **No.** SolidWorks Agent is licensed under the **PolyForm Noncommercial License 1.0.0**. Commercial use (including company production, paid CAD/engineering services, commercial software integration, or SaaS hosting) is strictly prohibited without a written commercial license from the copyright holder; unauthorized commercial use will be legally enforced.

---

## License & Legal Notice

- **License**: **[PolyForm Noncommercial License 1.0.0](LICENSE)** (Source-available, **Noncommercial Use Only** — unauthorized commercial use is strictly prohibited and subject to legal enforcement; contact the author for commercial licensing).
- **Trademarks**: SOLIDWORKS® is a registered trademark of Dassault Systèmes SOLIDWORKS Corp. Competition benchmarks reference publicly available past exam papers for technical evaluation.
