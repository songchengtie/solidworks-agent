# SolidWorks Agent

A **SOLIDWORKS 2024** automation engine built for **professional mechanical design—especially massive assemblies**.

Provides AI agents (Claude Code, Codex, Cursor) with offline assembly indexing, isolated trial-fits, interference root-cause attribution, fully defined parametric modeling, GB engineering drawings, and material-sorted fabrication packs.

[Download v1.4.0](https://github.com/songchengtie/solidworks-agent/releases/download/v1.4.0/solidworks-agent-v1.4.0-win-x64.zip) · [Gear pump demo · 90 s MP4](https://github.com/songchengtie/solidworks-agent/releases/download/v1.3.1/solidworks-agent-gear-pump-demo-v3.3.mp4) · [中文首页](README.md) · [中文指南](README.zh-CN.md) · [Benchmarks](docs/assembly-performance.zh-CN.md) · [Report an issue](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md)

[![Gear pump modeling and assembly preview. Click to download the 90-second video with sound](docs/gear-pump-demo.webp)](https://github.com/songchengtie/solidworks-agent/releases/download/v1.3.1/solidworks-agent-gear-pump-demo-v3.3.mp4)

Watch the shaft take shape, the tooth spaces repeat in a circular pattern, and both shafts slide into place. The 16 part designs use 59 fully defined sketches. The assembly contains 35 instances and 68 mates. A simulated prompt opens the video, followed by time-lapse footage from SOLIDWORKS.

<table>
  <tr>
    <td width="42%" align="center">
      <img src="docs/exam15-assembly.png" alt="Milling fixture 3D assembly generated from a 5-page CAD exam PDF" />
      <br />
      <sub>3D Assembly (29 native parts / 33 instances)</sub>
    </td>
    <td width="58%" align="center">
      <img src="docs/exam15-drawing.png" alt="Auto-generated GB A1 assembly drawing with 4 views, 17 balloons, and 29-row BOM" />
      <br />
      <sub>GB A1 Drawing (1:1 / 17 balloons / 29-row BOM)</sub>
    </td>
  </tr>
</table>

The milling fixture above was generated from a **5-page 15th Chinese National CAD Exam PDF** in a blind test. In **57 minutes 43 seconds**, the system produced **29 native `.SLDPRT` files** (including a 29-sketch cast base), passed independent cold-reopen checks with **every sketch fully defined and zero fixed relations**, and built the **33-instance assembly**. Subsequent runs generated the GB A1 drawing shown above, cutting drawing time from `381.39 s` to **`52.87 s`**.

Across the 23 parts with reference models, total volume deviation was `1.78%`, with 8 individual parts within `1%`; assembly instances were placed using absolute coordinates. [View part-by-part evaluation and notes →](docs/exam15-blind-benchmark.zh-CN.md)

We tested `asm collect` on **25 reference assemblies** from the first 18 editions of the competition with all dependencies in place. Each assembly took a single SolidWorks session to check interference, capture part geometry and measure selected pairs. With the same engine build, SolidWorks sessions fell from **75 to 25** and total runtime dropped from **72.06 to 30.61 minutes**, saving **57.52%**. [Assembly benchmark →](docs/national-assembly-benchmark.zh-CN.md) · [Per-assembly CSV](docs/national-assembly-cases.csv)

---

## Key Engineering Capabilities

1. **In-Process C# Engine and Millisecond Offline Index**

   On the **1,840-instance, 3,994-mate** ROBOCON robot (`BR v4.1.7`), legacy out-of-process `pywin32` traversal and serialization took **232 seconds**. Moving execution into an in-process C# engine reduced that stage to **2.4 seconds** and total inspection time from **342 s to 115 s**. Once captured, offline part-reuse lookups complete in a median of **1.7 ms** without launching SolidWorks. [See full timing records →](docs/assembly-performance.zh-CN.md)

2. **Fully Defined Sketch Enforcement and Cold-Reopen Verification**

   Parametric modeling enforces sketch constraint status and prohibits batch `Fix` relations as a substitute for editable geometry. In production mode, write operations reopen saved files in a separate SolidWorks process to verify rebuild health and sketch definitions.

3. **Isolated Trial-Fits and Interference Attribution**

   Modified parts are automatically refitted into an isolated copy of the assembly, comparing static interference volumes before and after by full instance path:
   - **Gear-pump bushing case**: Enlarging the OD from `Ø20` to `Ø20.4 mm` returned zero mate errors while introducing four new interferences with the supports.
   - **Spacer case**: Simultaneously changing thickness (`10 → 10.4 mm`) and cross hole (`Ø6 → Ø6.2 mm`) displaced a gear by `0.4 mm`, producing `172.22 mm³` of new interference with a locknut. With `--diagnose`, `adapt` reverts each dimension individually: restoring the hole leaves the interference intact; restoring thickness eliminates it.

4. **GB Engineering Drawings and Material-Sorted Fabrication Packs**

   `fab-pack` classifies parts by naming and material into aluminum (STEP + GB drawing), steel (STEP + DXF + PDF), carbon plate (largest planar face exported as 1:1 watermark-stripped DXF), 3D prints (STL), and purchased hardware (BOM only), accompanied by `加工BOM汇总.csv`. A four-material pipeline from part generation to A3 drawings and fabrication packaging completed in **152 seconds** across 2 SolidWorks launches. [Full benchmark report →](docs/benchmarks-v1.1.0-beta.1.zh-CN.md)

---

## Positioning vs. Existing SolidWorks AI Toolkits

The SolidWorks AI automation ecosystem on GitHub currently follows two primary directions:

- **Comprehensive CAD Skill Suites**: Led by the largest repository in this space, [wzyn20051216/solidworks-automation-skill](https://github.com/wzyn20051216/solidworks-automation-skill) (spanning SolidWorks parts and GD&T drawings, AutoCAD, headless OCCT formats, and the CAD Studio desktop app), alongside [delancy827/solidworks-skills](https://github.com/delancy827/solidworks-skills) and [Haruhi764/OmniSolidWorks-Skill](https://github.com/Haruhi764/OmniSolidWorks-Skill), which focus on knowledge bases, part workflows, and general drawing verification.
- **Interactive SolidWorks MCP Servers**: Including [alisamsam/Solidworks-MCP](https://github.com/alisamsam/Solidworks-MCP), [vespo92/SolidworksMCP-TS](https://github.com/vespo92/SolidworksMCP-TS), [andrewbartels1/SolidworksMCP-python](https://github.com/andrewbartels1/SolidworksMCP-python), and [hjbaard/SolidWorks-MCP](https://github.com/hjbaard/SolidWorks-MCP), designed primarily for single-part modeling, small assemblies, and live control of the active window.

SolidWorks Agent focuses specifically on **multi-round revision workflows, assembly-level verification, and fabrication delivery for 1,000+ part assemblies**:

| Dimension | Comprehensive CAD Skill Suites | Interactive SolidWorks MCP Servers | SolidWorks Agent |
| --- | --- | --- | --- |
| **Primary Focus** | Broad desktop CAD ecosystem (multi-CAD / open formats / desktop studio / GD&T review) | Conversational live control of the active SolidWorks window | **Multi-round revisions, verification, and shop delivery for massive assemblies** |
| **Execution Engine** | Multi-backend routing (Python COM / add-in / OCCT, etc.) | Out-of-process COM (Python / Node / external C#) per call | **Single registration-free in-process C# engine** (`232 s → 2.4 s` traversal & serialization) |
| **1,000+ Part Queries** | Geared toward parts and standard structural diffs | Tied to the open document; re-traverses across sessions | **Persistent local index + hash-based incremental recapture** (`1.7 ms` lookup with SW closed) |
| **Interference Attribution** | Part readback and delivery freshness gates | Point-in-time static interference checks | Isolated trial-fit, **full-path before/after volume diffs**, and single-variable rollback |
| **Delivery & Isolation** | Desktop review gates and multi-format export | Direct edits on the live session and individual exports | Cold-reopen fully-defined verification + **material-sorted fabrication pack** (incl. watermark-stripped DXF) |

---

## Capabilities & Benchmarks

| Module | Capabilities | Measured Result |
| --- | --- | --- |
| **Assembly Index & MCP** | Offline lookup for reuse, mates, nearby parts; incremental recapture; 23 read-only assembly tools | `BR v4.1.7` single-part edit: `360 s → 217 s` |
| **Assembly Geometry** | Capture geometry by occurrence and measure clearance and interference volume for selected pairs | **932 part occurrences, 29,994 faces** and **1,066 pairs** across 25 assemblies |
| **Parametric Modeling** | 16 native features: extrude/cut, revolve, slots, patterns, mirror, shell, tilted planes, loft, pipe sweep, helix | 29/29 exam parts fully defined on reopen |
| **Mates & Motion Checks** | 13 native mate types incl. width, symmetric, limit, rack/pinion, gear (supports imported cylinder faces) | 17T:136T gear test: `-40° → +5.000°` |
| **Interference Attribution** | Isolated copy trial-fit, before/after volume diffs, single-variable dimension rollback | Isolated `172.22 mm³` clash to thickness |
| **STEP Verification** | Match exported parts to native occurrences and compare placements, solid counts and volumes | Matched all **46 occurrences** in the 17th edition sample and pinpointed **one missing solid** |
| **Drawings & Fab Pack** | `.SLDDRW` / PDF / DWG / watermark-stripped DXF with BOM & balloons; material-sorted output | 4 materials, 2 launches, `152 s` |

---

## Quick Start

Requirements: **Windows x64**, **SOLIDWORKS 2024** (tested on SP5.0), and **Python 3.12** (with the `py` launcher).

```powershell
# 1. Install dependencies and verify environment
py -3.12 -m pip install -r .\app\requirements.txt
.\swjob.cmd doctor --json

# 2. Capture an assembly index and query offline (update path, filename, and config)
.\swmodel.cmd asm capture robot01 C:\CAD\Robot Robot.SLDASM Default --execute
.\swmodel.cmd asm find robot01 Bushing

# 3. Export GB drawings and a material-sorted fabrication pack
.\swjob.cmd sheet quick drw01 C:\CAD\Robot\Robot.SLDASM --formats slddrw,pdf,dwg --bom --out .\drw --execute
.\swjob.cmd fab-pack quick fab01 C:\CAD\Robot\Robot.SLDASM --out .\fab --drawings --execute
```

> If a fresh installation reports `lock_state: "absent"`, follow the one-time lock initialization command in the [setup guide](README.zh-CN.md#安装和检查).

For rectangular plates, [dimension hole groups](docs/hole-chains.md#english) directly on the part view. You can specify hole sizes, spacing, countersinks and tolerances.

`doctor` reports the internal version `1.0.0`. The v1.4.0 ZIP includes the [native job tools](docs/native-tools.md) and [candidate filters](docs/candidate-coverage.md). For STEP readback, install `cadquery-ocp` separately.

[Mate checks for multi-component assemblies](docs/mate-coverage.md)

### Connect MCP (Claude Code / Codex / Cursor)

Merge the following entry into your client's `mcpServers` configuration and adjust the executable path. `--assembly-only` exposes **23 read-only tools** and the default server exposes **44 tools**. CAD write and export jobs run via the CLI.

```json
{
  "mcpServers": {
    "solidworks-agent": {
      "command": "cmd.exe",
      "args": ["/d", "/c", "C:\\Tools\\solidworks-agent\\swmodel.cmd", "serve", "--assembly-only"]
    }
  }
}
```

Example prompt: *"Use `assembly_list` to locate `robot01`, group all Bushing instances by subassembly, and list their direct mates and static interferences."*

<details>
<summary>Offline check of bundled interference attribution data (no SolidWorks required)</summary>

With Python 3.12 installed:

```powershell
$r = .\swmodel.cmd examples --job make-704652985be796408ef9 | ConvertFrom-Json
$r.evidence_detail.controls | Format-Table restore, back_to_mm, still_added_or_increased_count
```

</details>

---

## Feedback & License

Due to differences across drawing templates, localized configuration names, and imported geometry, please [open an issue](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md) with your SolidWorks version, executed command, error output, and a minimal reproduction case (or cropped screenshots for confidential models).

Proactive Issue and PR guidance is built into `AGENTS.md` (with `CLAUDE.md`), MCP server instructions, and unexpected C#/Python runtime failures. Generate sanitized drafts offline (never launches SolidWorks, never auto-submits, and warns if CAD files appear in a PR diff):

```powershell
# Draft a sanitized bug report (optionally attach --job <ID>)
.\swmodel.cmd feedback --job <ID> --out .\issue-draft.md

# Draft a PR summary and scan changed files for accidental CAD artifacts
.\swmodel.cmd feedback --pr --out .\pr-draft.md
```

Fixes and regression cases are welcome via [pull requests](https://github.com/songchengtie/solidworks-agent/compare).

[Contributing](CONTRIBUTING.md) · [Changelog](CHANGELOG.md) · [PolyForm Noncommercial 1.0.0](LICENSE)
