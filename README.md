# SwJob — In-Process SolidWorks 2024 Automation CLI & MCP Server for AI Agents

> **Beta `v1.1.0-beta.1`** · [中文文档 (README.zh-CN.md)](README.zh-CN.md) · [Benchmarks (ZH)](docs/benchmarks-v1.1.0-beta.1.zh-CN.md) · [29-Part Fixture Test (ZH)](docs/exam15-blind-benchmark.zh-CN.md) · [Changelog](CHANGELOG.md) · **License**: [Noncommercial Only (Commercial Use Prohibited Without License)](LICENSE)

**SwJob** is a source-available **in-process C# automation CLI and Model Context Protocol (MCP) server for SOLIDWORKS 2024** on Windows x64. Built for AI coding agents (Claude Code, Codex, Antigravity, Gemini CLI, Hermes) and mechanical engineers, it executes declarative JSON CAD jobs inside isolated background SolidWorks sessions—covering parametric part modeling, multi-hundred-part assembly editing, incremental assembly recapture, static interference checking, 2D engineering drawings, and batch fabrication exports—with mandatory cold-reopen verification and fully defined sketch enforcement (`status=3, fixed=0`).

> **Independence & Disclaimer**: SwJob is an independent personal project. It is **not affiliated with, endorsed by, or sponsored by** Dassault Systèmes SOLIDWORKS Corp. or any competition committee, robotics league, or AI provider. All benchmark data comes from self-run tests on a single local Windows x64 workstation and is provided for technical reference only.

---

## What Problems Does SwJob Solve?

Most SolidWorks automation scripts attach to an open GUI session over out-of-process COM, mutate live CAD files directly, skip post-save verification, and break on nested-folder or lightweight assemblies. **SwJob** is designed around four engineering guarantees:

1. **In-Process C# Execution (`SwJob.Core.dll`)**: Runs directly on a dedicated background `sldworks.exe` STA thread via a lightweight bootstrapper instead of slow cross-process scripting, eliminating random RPC disconnects on 200+ file assemblies.
2. **Workspace Copy Isolation & Mandatory Cold-Reopen**: Never attaches to your open SolidWorks window or edits source files in place. Every write job runs in an isolated copy and is verified by launching a second clean SolidWorks process in read-only mode (`verification="verified"`) with SHA-256 receipts.
3. **Hard Sketch Quality Gate (`status=3, fixed=0`)**: Every generated sketch must solve as **Fully Defined** without bulk-fix shortcuts, or the job fails fast.
4. **User Preference Protection**: Snapshots and restores SolidWorks hand-drawing toggles (`swInputDimValOnCreate`, `swEdgesDynamicHighlight`, `swSketchAcceptNumericInput`) and add-in startup state before and after every session.

---

## Feature Matrix: SwJob vs. Conventional SolidWorks Scripting

| Dimension | SwJob (`v1.1.0-beta.1`) | Typical Out-of-Process COM Scripts | Basic SolidWorks MCP Wrappers |
|---|---|---|---|
| **Runtime Architecture** | In-process C# `.NET Framework` worker on dedicated STA thread | Cross-process COM marshaling from external interpreter | Usually forwards calls to active GUI session |
| **Source File Safety** | Isolated `work/` copy + FIFO queue lock + SHA-256 manifest seal | Often edits source files directly | Often mutates active document in place |
| **Post-Write Verification** | Independent cold-reopen process verifies rebuild, hashes & sketches | Rarely verified after save/close | Usually trusts in-memory state |
| **Sketch Constraint Gate** | Hard check: `GetConstrainedStatus() == 3` and `fixed == 0` | Manual check | Usually unchecked |
| **Large Assemblies (200+ files)** | Nested subdirs, duplicate-name disambiguation, lightweight auto-resolve, **incremental recapture** | Flat paths; brittle on lightweight subassemblies | Mostly single-part demos |
| **Drawings & Manufacturing Output** | `drawing_sheet` (BOM, balloons, PDF/DWG/DXF, OS read-only guard) + `fab_pack` + DXF watermark cleanup | Ad-hoc custom scripts | Rarely included |

---

## Core Capabilities (17 Native Operations)

### 1. Parametric Part Modeling (`build_part` — 16 Feature Kinds)
- **Solids & Cuts**: `boss`, `cut`, `polygon_cut`, `revolve`, `revolve_cut`, `loft` (solid & thin-walled), `pipe_sweep` (2D line+arc hollow/solid tubes), `helix_sweep` (3D coil springs).
- **Detail & Pattern Features**: `fillet`, `chamfer` (`all_edges`, `edge_points` via `ICurve.GetClosestPointOn`, or `face_edges`), `circular_pattern` (with `seed` & `equal_spacing`), `linear_pattern` (1D/2D), `mirror` (feature or body), `shell` (`open_faces`), `counterbore`, `countersink`.
- **2D Sketch Primitives & Planes**: `polygons`, `circles`, straight & arc `slots`, mixed line+arc `contours`, tilted reference planes (`tilt_axis` + `tilt_angle_deg`).

### 2. Assembly Modeling, Mates & Kinematics (`assembly_create`, `assembly`, `turn`)
- **13 Native Mate Types**: `concentric`, `coincident`, `distance`, `parallel`, `perpendicular`, `angle`, `tangent`, `gear` (circular edge, `sketch_segment`, or imported cylindrical `face`), `rack_pinion`, `width`, `symmetric` (part face or `assembly_plane`), `limit_distance`, `limit_angle`.
- **Component Control**: `insert`, `remove`, `replace` (`ReplaceComponents2`), `redirect` (`ReplaceReferencedDocument`), `motion`, `fix`, `float`, `suppress`, `unsuppress`.
- **Transmission & Trial Verification**: `turn` (`drag` or `method: "angle"` for exact gear-ratio measurement), `probe` (trial dimension edits with auto-restore), `clash` (static interference), `pairs`, `shape`, `stock` (fastener sizing), `pattern`.

### 3. Large-Assembly Perception, Incremental Recapture & MCP (`swmodel.cmd`)
- **Incremental Recapture**: `swmodel.cmd asm capture-incremental` reuses unchanged part records (`(file, config, sha256)`) with zero COM calls and reuses unchanged subassembly mate groups as a block.
- **Offline Assembly Queries**: `summary`, `review`, `find`, `focus`, `impact`, `path`, `nearby`, `fits`, `shapes`, `scan`, `diff`, `invalidate`, `render`, `explore`.
- **Read-Only MCP Server**: `swmodel.cmd serve --assembly-only` exposes 20 structured assembly query tools for AI coding agents.

### 4. Export, 2D Engineering Drawings & Fabrication Packs
- **`export`**: STEP, STL (auto single-file merge for assemblies), DXF (auto largest-planar-face 1:1 + optional `TEXT`/`MTEXT` watermark removal), PDF, Mass, BOM, PNG, and per-part batch export; Unicode/Chinese path ASCII staging.
- **`drawing_sheet` (`swjob.cmd sheet`)**: Template-based 2D drawings, 1st-angle projection, model/projected/section views (`exclude_parts`), assembly BOM + auto-balloons, technical notes, `.SLDDRW/.PDF/.DWG/.DXF` export with OS-level read-only protection on referenced models.
- **`fab_pack` (`swjob.cmd fab-pack`)**: Single-session batch manufacturing package sorted by material/filename rules (CNC aluminum, steel, carbon/FR4 plate DXF, 3D-printed STL, purchased hardware BOM-only) with UTF-8 BOM `加工BOM汇总.csv` + `fab_manifest.json`.
- **`props`**: Read, write, or delete SolidWorks custom properties with cold-reopen verification.

---

## Self-Run Benchmark Measurements (SOLIDWORKS 2024 SP5.0, Windows x64)

Measured locally on SOLIDWORKS 2024 SP5.0 (`32.5.0.0048`) using `SwJob` `v1.1.0-beta.1` (no external audit or third-party certification):

| Test Case | Model Scale | Measured Result | Notes |
|---|---|---|---|
| **Incremental Assembly Recapture** | 207 files / 1,840 instances / 3,994 mates (1 part modified) | Full `360.03 s` → Incremental **`217.44 s`** | **1.66×** total speedup; feature scan **12.15×** faster (`32.2 s → 2.65 s`, 203/204 parts reused without COM calls) |
| **Nested Subdirs + Lightweight Resolve** | 201 files / 83 unique parts / 1,042 instances (incl. duplicate backup folders) | **`146.68 s`**, `lightweight_left=0` | Auto-resolved 85 lightweight components via `SetSuppression2(3)`; mass `16.494884 kg` matches BOM `16.494884 kg` (`1.08e-11 kg` delta) |
| **Single-Manifest 2-Cold-Start Merge** | 7 steps (`build_part×2` → `assembly_create` → `trace` → `clash` → `shape` → `export`) | **`102.49 s`** (**2 SW starts** vs. 6) | 4/4 trailing read-only steps hit `open.reused` inside the cold-reopen session |
| **End-to-End Drawing + Fab Pack** | 8 steps (4 parts → assembly → 2 drawings → `fab_pack`) | **`151.93 s`** (**2 SW starts**, 0 drift) | OS read-only guard prevents `SaveAs3` from modifying referenced CAD models |
| **Spur Gear Ratio Check** | Imported STEP 136T gear (0 sketches) + 17T pinion (`45.9 mm` CD) | **`-40.000000°` → `+5.000000°`** | Exact `17:136` (`0.125`) ratio via `turn method="angle"`, `0.000000 mm` translation |
| **Blind 29-Part Milling Fixture Test** | 5-page engineering drawing PDF → 29 parts + 33-instance assembly | **57m 43s**; 29/29 parts verified (`status=3, fixed=0`) | `+1.78%` aggregate volume error across 23 reference parts (`4/23` exact `0.00%`, `8/23 ≤ 1%`, `15/23 ≤ 10%`) |
| **Offline Regression Suite** | 198 unit & contract checks (no SW launch) | **198 / 198 passed** | `offline.py` 72, `offline_native.py` 73, `offline_migration.py` 27, `profile_mode.py` 2, `unittest` 24, `ruff` 0 errors |

---

## Quick Start

### Prerequisites
- **Windows x64** + **SOLIDWORKS 2024** (`32.x`)
- **Python 3.12+** (standard library + optional `app/requirements.txt`)
- Windows built-in `.NET Framework 4.x` (`csc.exe`, used by `app/build.ps1`)

### Build & Verify Locally
```powershell
git clone https://github.com/songchengtie/swjob.git
cd swjob
.\app\build.ps1 -DirectOnly
.\swjob.cmd doctor --json

# Run offline checks (does not launch SolidWorks)
python app\tests\offline.py
python app\tests\offline_native.py
python app\tests\offline_migration.py
python app\tests\profile_mode.py
python -m unittest discover -s app\tests -p "test_*.py"
```

### Example Commands
```powershell
# Export STEP + Mass + BOM from a nested or lightweight assembly
.\swjob.cmd export quick exp-01 .\Robot.SLDASM --formats step,mass,bom --rebuild auto --out .\out --execute

# Read or set custom properties (writes automatically cold-reopen verify)
.\swjob.cmd props read prop-01 .\Bracket.SLDPRT --execute
.\swjob.cmd props set prop-02 .\Bracket.SLDPRT Material=6061-T6 Process=CNC --execute

# Incremental large-assembly capture
.\swmodel.cmd asm capture base-01 .\Robot.SLDASM --execute
.\swmodel.cmd asm capture-incremental inc-01 base-01 .\RobotDir --rebuild auto --execute

# Generate a 2D drawing or fabrication pack
.\swjob.cmd sheet quick drw-01 .\Robot.SLDASM --template gb_a3.drwdot --formats slddrw,pdf,dwg --bom --out .\drw --execute
.\swjob.cmd fab-pack quick fab-01 .\Robot.SLDASM --out .\fab_out --drawings --execute

# Run read-only Assembly MCP server
.\swmodel.cmd serve --assembly-only
```

### MCP Server Config (Claude Code / Codex / Cursor / Antigravity)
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

1. **Blank 2D views & PNGs in fully hidden mode (`KeepInvisible=true`)** (`P0`): SolidWorks 2024 exports complete drawing frames, BOM tables, and notes in hidden mode, but omits HLR model edges inside views (and outputs blank PNGs); `SWJOB_ALLOW_FRAME=1` currently trips `Batch.Guard()` (`taken_over`) when SolidWorks toggles `UserControl=true`.
2. **`revolve` + `contours` shared endpoints** (`P1`): Contour vertices are not yet added to `placedIds`, causing duplicate axis dimensions if `centerline` shares endpoints with a contour (workaround: extend `centerline` by `2 mm`).
3. **`drawing_sheet` `sheet_scale` override** (`P1`): Child views currently inherit the `.drwdot` default scale unless view-level `scale` is explicitly provided.
4. **Large-angle (>300°) arc constraints & tight `1e-8 m` tolerance** (`P2`): Large C-arcs in `Contours()` may over-constrain; `Drive()` currently uses `1e-8 m` read-back tolerance; thin `loft`/`pipe_sweep` expands outward (`ThinType=0`).

---

## FAQ

**Q: How can AI agents automate SOLIDWORKS 2024 reliably without breaking open CAD sessions?**
A: SwJob runs a compiled C# worker inside a dedicated background `sldworks.exe` process on isolated file copies, validates every write via a second cold-reopen SolidWorks instance, and exposes structured CLI/JSON and MCP interfaces.

**Q: Does SwJob require Python COM wrappers?**
A: No. All SolidWorks API calls execute in-process in C# (`app/core/*.cs`). Python is only used for CLI plan generation, offline querying, and the MCP server layer.

**Q: Can I use SwJob commercially?**
A: **No.** SwJob is released under the **PolyForm Noncommercial License 1.0.0**. Commercial use (including company internal production, paid engineering/CAD services, commercial software integration, or SaaS hosting) is strictly prohibited without a separate written commercial license from the copyright holder. Unauthorized commercial use will be pursued legally.

---

## License & Commercial Use Policy

Licensed under the **[PolyForm Noncommercial License 1.0.0](LICENSE)** (source-available, **noncommercial use only**).
- **Permitted**: Personal study, academic research, hobby projects, and qualifying noncommercial organizations.
- **Prohibited without written license**: Any commercial use. Unauthorized commercial use is subject to legal enforcement. Contact the repository owner for commercial licensing.
