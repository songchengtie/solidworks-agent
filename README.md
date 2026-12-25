# SwJob — Native In-Process SolidWorks Automation CLI & MCP Server for AI Agents

> **Beta Release `v1.1.0-beta.1`** · [中文文档 (README.zh-CN.md)](README.zh-CN.md) · [Full Benchmarks (ZH)](docs/benchmarks-v1.1.0-beta.1.zh-CN.md) · [15th National CAD Competition Blind Benchmark (ZH)](docs/exam15-blind-benchmark.zh-CN.md) · [Changelog](CHANGELOG.md)

**SwJob** is an open-source, zero-`pywin32`, **in-process C# automation runtime, CLI, and MCP server for SOLIDWORKS 2024**. It lets AI coding agents (Claude Code, Codex, Antigravity, Gemini CLI, Hermes) and mechanical engineers programmatically build parametric parts, create and edit large assemblies, run static interference checks, recapture large assemblies incrementally, generate GB engineering drawings, and batch-export robotics fabrication packs — with **isolated work copies**, **mandatory cold-reopen verification**, and **hard sketch constraint gates (`status=3, fixed=0`)**.

---

## Why SwJob? (Comparison vs. Raw `pywin32` & Thin MCP Wrappers)

| Capability | SwJob (`v1.1.0-beta.1`) | Raw `pywin32` / COM Scripts | Thin SolidWorks MCP Wrappers |
|---|---|---|---|
| **Execution Engine** | **In-process C# STA** (no `pywin32`, no cross-process COM marshaling) | Out-of-process Python COM (slow, fragile RCW disconnects) | Usually wraps `pywin32` or active GUI session |
| **Session Isolation** | Dedicated background `sldworks.exe` PID + isolated `work/` copy + FIFO queue lock | Often attaches to user's open SolidWorks via `DispatchEx` | Often mutates user's live document directly |
| **Verification Gate** | **Mandatory independent cold-reopen** (`verification="verified"`) + SHA-256 tamper-evident receipts | None (in-memory state can lie after save) | Rarely verified across process restart |
| **Sketch Quality Gate** | **Hard `status=3` (Fully Defined) & `fixed=0`** enforcement on every generated sketch | Manual; under-defined / bulk-fixed sketches slip through | Rarely enforced |
| **User Preference Safety** | Snapshots & restores user SolidWorks hand-drawing options (`10/119/372`) & Add-in startup flags | Global toggle leaks common | Rarely protected |
| **Large Assemblies (200+ files)** | Nested subdirs, backup filename disambiguation, lightweight auto-resolve (`SetSuppression2(3)`), **true incremental recapture** | Flat paths, breaks on lightweight/nested subassemblies | Typically single-part or small-assembly demos |
| **2D Drawings & Fab Packs** | Native `drawing_sheet` (GB templates, BOM, balloons, DWG/DXF/PDF, OS read-only guard) + `fab_pack` + **DXF education watermark stripper** | Custom per-project scripts | Mostly absent |

---

## Empirical Benchmarks (SOLIDWORKS 2024 SP5.0, Windows x64)

All numbers below are measured directly on real CAD models and live SolidWorks 2024 SP5.0 (`32.5.0.0048`) runs (zero synthetic estimates):

### 1. Large Robotics Assembly Performance

| Benchmark | Assembly Scale | Result | Key Takeaway |
|---|---|---|---|
| **Incremental Recapture** (`swmodel.cmd asm capture-incremental`) | **207 files / 1,840 instances / 3,994 mates** (ROBOCON robot `BR v4.1.7`, 1 part modified) | Full `360.03 s` → Incremental **`217.44 s`** | **1.66× overall speedup** (`-142.6 s`); feature scan **12.15× faster** (`32.2 s → 2.65 s`, 203/204 parts reused with zero COM calls); 11 unchanged subassembly mate groups reused |
| **Nested Subdirs + Lightweight Auto-Resolve** (`swjob.cmd export quick`) | **201 files / 83 unique parts / 1,042 instances** (quadruped robot with `臂模块\` & `改前备份_*\` duplicate basenames) | **`146.68 s`**, `lightweight_left=0` | Auto-resolved 85 lightweight components via `SetSuppression2(3)` fallback; mass `16.494884 kg` matches BOM `16.494884 kg` within `1.08e-11 kg`; `changed=[]` |
| **2-Cold-Start Merged Pipeline** (`build_part` → `assembly_create` → `trace` → `clash` → `shape` → `export`) | 7-step single manifest | **`102.49 s`** (**2 SW launches** vs. 6) | 4/4 trailing read-only steps hit `open.reused` inside the cold-reopen verification session |
| **End-to-End Fabrication Pipeline** (`build_part×4` → `assembly_create` → 2× GB A3 drawings → `fab_pack`) | 8-step single manifest | **`151.93 s`** (**2 SW launches**, 0 file drift) | OS-level `FileAttributes.ReadOnly` guard around `SaveAs3` prevents SolidWorks from dirtying referenced models |
| **Real 17T : 136T Steering Gear Transmission** (`gear` + `turn method="angle"`) | Imported STEP 136T gear (0 sketches) + 17T pinion (`45.9 mm` center distance) | **`-40.000000°` → `+5.000000°`** | Exact `17/136 = 0.125` physical gear ratio, `0.000000 mm` translation error |

### 2. Blind National CAD Competition Benchmark (15th China National College Advanced Graphics Competition, Mechanical Exam A)

An autonomous AI agent (**Gemini Helium High**) solved the complete, unseen 5-page **15th National Competition Mechanical Exam A** (milling fixture assembly — 29 parts including complex 29-sketch cast base, 10-sketch workpiece, dual coil springs, 33-instance assembly, and A1 drawing) using **only SwJob `v1.1.0-beta.1`** (zero `pywin32`, zero access to reference models), then graded blindly against the 23 official reference `.SLDPRT` models:

| Metric | Measured Result |
|---|---|
| **Total End-to-End Time** | **57 min 43 s** (reading 5-page PDF → 29 parts → 33-instance assembly → clash reduction → 30 STEPs → A1 drawing) |
| **Part Completion & Sketch Gate** | **29 / 29 parts** built (`bodies=1`), **100% cold-reopen `verified`**, **100% sketches `status=3, fixed=0`** |
| **Aggregate Volume Accuracy (23 ref parts)** | Reference `1,544,401.10 mm³` vs. Built `1,571,864.62 mm³` → **`+1.78%` total error** |
| **Per-Part Volume Accuracy** | **4 / 23 exact `0.00%`** · **8 / 23 ≤ 1%** · **12 / 23 ≤ 5%** · **15 / 23 ≤ 10%** (29-sketch cast base: `+6.23%`) |
| **Offline Regression Suite** | **198 / 198 passing** (`offline.py` 72, `offline_native.py` 73, `offline_migration.py` 27, `profile_mode.py` 2, `unittest` 24, `ruff` 0 errors) |

---

## Core Capabilities (17 Native C# Operations)

1. **Parametric Part Modeling (`build_part`, 16 Feature Kinds — all sketches `status=3, fixed=0`)**:
   - Features: `boss`, `cut`, `polygon_cut`, `revolve`, `revolve_cut`, `fillet`, `chamfer` (`all_edges` / `edge_points` via `ICurve.GetClosestPointOn` / `face_edges`), `circular_pattern` (with `seed` & `equal_spacing`), `linear_pattern` (1D/2D), `mirror` (feature/body), `shell` (`open_faces`), `counterbore`, `countersink`, `helix_sweep` (3D coil springs), `loft` (solid & thin-walled), `pipe_sweep` (hollow/solid 2D line+arc tubes).
   - Sketch geometry: `polygons`, `circles`, straight & arc `slots`, mixed line+arc `contours`, tilted reference planes (`tilt_axis` + `tilt_angle_deg`).
2. **Assembly Creation & Editing (`assembly_create`, `assembly`, `reassemble`, 13 Native Mate Types)**:
   - Mates: `concentric`, `coincident`, `distance`, `parallel`, `perpendicular`, `angle`, `tangent`, `gear` (circular edge, `sketch_segment`, or imported cylindrical `face`), `rack_pinion`, `width`, `symmetric` (part face or `assembly_plane`), `limit_distance`, `limit_angle`.
   - Component ops: `insert`, `remove`, `replace` (`ReplaceComponents2`), `redirect` (`ReplaceReferencedDocument`), `motion`, `fix`, `float`, `suppress`, `unsuppress`.
3. **Inspection, Diagnostics & Motion Verification**:
   - `trace` (with `base_trace` incremental reuse), `clash` (static interference), `pairs`, `shape`, `inspect`, `probe` (trial dimension edits with auto-restore), `turn` (`drag` or exact `method: "angle"` transmission-ratio verification), `stock` (fastener sizing), `pattern`, `part` (dimension/material edits), `props` (custom properties read/write/delete).
4. **Export, 2D GB Drawings & Robotics Fab Packs**:
   - `export`: STEP, STL (auto single-file merge for assemblies), DXF (auto largest-planar-face 1:1 + **education watermark `TEXT`/`MTEXT` stripping**), PDF, Mass, BOM, PNG, and per-part batch export; auto ASCII staging for Unicode/Chinese paths.
   - `drawing_sheet` (`swjob.cmd sheet`): GB templates, auto/explicit scale, 1st-angle projection, model/projected/section views (`exclude_parts`), assembly BOM + auto-balloons, technical notes, exports `.SLDDRW/.PDF/.DWG/.DXF`.
   - `fab_pack` (`swjob.cmd fab-pack`): Single-session robotics team fabrication pack sorted automatically by material/naming (`CNC Al`, `Steel`, `Carbon/FR4 Plate` 1:1 DXF, `3D Print` STL, `COTS` BOM-only) + UTF-8 BOM `加工BOM汇总.csv` + `fab_manifest.json`.
5. **Assembly Intelligence & MCP Server (`swmodel.cmd`)**:
   - Offline query & diff commands: `asm capture`, `asm capture-incremental`, `asm summary`, `asm review`, `asm find`, `asm focus`, `asm impact`, `asm path`, `asm nearby`, `asm fits`, `asm shapes`, `asm scan`, `asm diff`, `asm invalidate`, `asm render`, `asm explore`.
   - Read-only MCP server for AI agents: `swmodel.cmd serve --assembly-only` (20 assembly tools).

---

## Quick Start

### Requirements
- **Windows x64** with **SOLIDWORKS 2024** installed (tested on `32.5.0.0048` / SP5.0)
- **Python 3.12+** (only stdlib + optional packages in `app/requirements.txt`; **no `pywin32` required**)
- `.NET Framework 4.x` (`csc.exe` built into Windows, used by `app/build.ps1`)

### 1. Install or Build from Source
Download the prebuilt `swjob-v1.1.0-beta.1-win-x64.zip` from [GitHub Releases](../../releases), or build from source in ~3 seconds:

```powershell
git clone https://github.com/songchengtie/swjob.git
cd swjob
.\app\build.ps1 -DirectOnly
.\swjob.cmd doctor --json
```

### 2. Run Offline Verification (No SolidWorks Launch)
```powershell
python app\tests\offline.py
python app\tests\offline_native.py
python app\tests\offline_migration.py
python app\tests\profile_mode.py
python -m unittest discover -s app\tests -p "test_*.py"
```

### 3. Common CLI Workflows
```powershell
# Quick Mass + BOM + STEP export (handles nested subdirs & lightweight assemblies)
.\swjob.cmd export quick exp-01 .\Robot.SLDASM --formats step,mass,bom --rebuild auto --out .\out --execute

# Read or update custom properties (writes automatically cold-reopen verify)
.\swjob.cmd props read prop-01 .\Plate.SLDPRT --execute
.\swjob.cmd props set prop-02 .\Plate.SLDPRT Material=6061-T6 Process=CNC --execute

# Incremental large-assembly recapture (reuses unchanged parts & subassembly mates)
.\swmodel.cmd asm capture base-run .\Robot.SLDASM --execute
.\swmodel.cmd asm capture-incremental inc-run base-run .\RobotDir --rebuild auto --execute

# Generate GB A3/A1 drawing or robotics team fabrication pack
.\swjob.cmd sheet quick drw-01 .\Robot.SLDASM --template gb_a3.drwdot --formats slddrw,pdf,dwg --bom --out .\drw --execute
.\swjob.cmd fab-pack quick fab-01 .\Robot.SLDASM --out .\fab_out --drawings --execute

# Start read-only Assembly MCP server for Claude Code / Codex / Antigravity
.\swmodel.cmd serve --assembly-only
```

### 4. MCP Configuration Example (Claude Code / Codex / Cursor / Antigravity)
```json
{
  "mcpServers": {
    "swjob-assembly": {
      "command": "cmd",
      "args": ["/c", "C:\\path\\to\\swjob\\swmodel.cmd", "serve", "--assembly-only"]
    }
  }
}
```

---

## Known Beta Limitations (`v1.1.0-beta.1` → Planned for `v1.2`)

In the spirit of transparent engineering benchmarks, the 15th National Competition full blind test exposed **5 real edge cases** currently tracked for `v1.2`:

1. **Blank 2D drawing views / 3D PNGs under `KeepInvisible=true`** (`P0`): In fully hidden headless mode, SolidWorks 2024 outputs complete A1 title blocks, 30-row BOM tables, and notes, but skips HLR projection edges inside drawing views (and outputs blank PNGs). Setting `SWJOB_ALLOW_FRAME=1` currently triggers a false `taken_over` guard when SolidWorks toggles `UserControl=true`.
2. **`Contours()` + `revolve` shared endpoint over-constraint** (`P1`): When a `revolve` centerline shares endpoints with a `contours` segment, `placedIds` does not yet record contour vertices (workaround: extend `centerline` by `2 mm` beyond the contour).
3. **`drawing_sheet` `sheet_scale` override** (`P1`): Child views inherit the `.drwdot` template default scale (`1:2`) unless view-level `scale` is explicitly specified.
4. **Large-angle (>300°) arc radial constraints in `Contours()`** (`P2`): May over-constrain in SolidWorks' sketch solver (workaround: build full circle + cut).
5. **Tight `1e-8 m` dimension read-back tolerance & outward-only thin loft/sweep** (`P2`): `Drive()` currently enforces `0.00001 mm` tolerance; `loft`/`pipe_sweep` thin thickness currently expands outward (`ThinType=0`).

---

## FAQ

**Q: How does SwJob automate SolidWorks 2024 without `pywin32`?**
A: SwJob runs a compiled C# `.NET Framework` worker (`SwJob.Core.dll`) in-process inside a dedicated background `sldworks.exe` STA thread via a lightweight SWBasic bootstrapper (`SwJob.swb` + `SwJob.Adapter.dll`), orchestrated by `swjob.exe` over JSON manifests and tamper-evident receipts.

**Q: Why does SwJob default to independent cold-reopen verification?**
A: SolidWorks' in-memory document state can mask broken references, unsaved sketch states, or mate rebuild errors that only appear after saving and reopening. In `production` profile (`swjob.cmd`), every write job launches a second clean SolidWorks process in read-only mode to verify file hashes, feature errors, sketch statuses (`status=3, fixed=0`), and trailing read-only operations. For fast local iteration, `swjob-dev.cmd` (`dev-fast`) skips cold-reopen while keeping copy isolation.

**Q: Will SwJob interfere with my open SolidWorks window or custom sketch settings?**
A: No. SwJob never attaches to an existing `sldworks.exe` PID, operates strictly on isolated copies under `%LOCALAPPDATA%\SwJob`, and snapshots/restores SolidWorks system toggles (`swInputDimValOnCreate`, `swEdgesDynamicHighlight`, `swSketchAcceptNumericInput`) before and after every session.

**Q: Can SwJob strip SolidWorks Educational Edition watermarks from DXF laser-cutting files?**
A: Yes. `export`, `drawing_sheet`, and `fab_pack` strip `TEXT`/`MTEXT` entities from the DXF `ENTITIES` section by default (`strip_dxf_watermark: true`) and report `stripped_text_entities` in the JSON receipt.

---

## License

MIT License — see [LICENSE](LICENSE).
