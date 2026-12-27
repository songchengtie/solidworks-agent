# SolidWorks Agent

AI-assisted assembly inspection, parametric edits, trial fits and drawing export for SOLIDWORKS 2024. Capture an assembly once, query its components and mates offline, then test revisions on isolated copies.

[Download v1.2.1](https://github.com/songchengtie/solidworks-agent/releases/download/v1.2.1/solidworks-agent-v1.2.1-win-x64.zip) · [中文首页](README.md) · [User guide in Chinese](README.zh-CN.md) · [Case data](docs/national-assembly-cases.csv) · [Report an issue](https://github.com/songchengtie/solidworks-agent/issues/new?template=bug.md)

> The combined geometry pass, pair comparisons and STEP placement checks are on `main`. [Build from source](CONTRIBUTING.md#从源码编译) to use them. The v1.2.1 download predates these changes.

## National CAD competition benchmarks

### Reading 25 existing assemblies

The original directories yielded 17 successful captures, six missing-dependency reports and two open failures. Adding 33 dependencies to isolated copies allowed all 25 captures to complete. The 519 input files retained their original hashes. The captured models still included 291 underdefined sketches and one overdefined sketch.

| Check | Observed result | Limits |
| --- | --- | --- |
| Assembly interference, shapes and selected distances | The separate passes took 75 sessions and 72.06 minutes. The updated combined pass took 25 sessions and **36.50 minutes**. | 49.35% less elapsed time. 24 of 25 cases were faster. The detailed report also includes a same-engine comparison. |
| Geometry | All **932 part occurrences** and 29,994 faces were read. Of 1,066 selected pairs, 1,060 met the repeatability criteria. | 25 pairs remained unknown and 29 had volume disagreements across methods. Only 8 of 25 normalized reports matched in full. |
| STEP readback | All 25 exports reported zero warnings. **14 passed the combined checks and 11 needed review.** | 930 placements matched, two hidden occurrences were absent, 22 of 925 comparable volumes differed and five volumes remained unknown. |

In case 17a, all 46 placements matched. One occurrence contained a closed shell and an open shell, with zero solids. Counting placements alone would have missed that loss.

[Methods and full results in Chinese](docs/national-assembly-benchmark.zh-CN.md) · [Per-case CSV](docs/national-assembly-cases.csv)

### Building one fixture from a five-page exam paper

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

In an earlier blind test, the agent generated 29 native part types and placed 33 occurrences in **57 min 43 s**. All part sketches were fully defined on cold reopen with zero fixed relations. The assembly used absolute positions and zero mates, so motion remains unverified.

- **Accuracy.** Of 23 part types with references, eight were within 1% by volume. Summed volumes differed by +1.78%. Adding the absolute per-part differences before dividing by the reference total gives **7.71%**. Oversized and undersized parts offset one another in the first metric.
- **Drawings.** The first A1 drawing had a frame and table but no projected lines in four views. The image above shows a later output. Four subsequent runs with identical drawing inputs took 381.390 to 52.868 seconds. The page and four views rendered identically at 144 dpi. A separate balloon check covered 17 of 29 BOM items.

[Part-by-part results and follow-up in Chinese](docs/exam15-blind-benchmark.zh-CN.md)

## Engineering checks

| Question | Evidence |
| --- | --- |
| Where is this part used? | A 1,840-occurrence assembly with 3,994 mates took 248.12 s to capture. After loading the index, the median `impact` lookup took 1.707 ms. Recapture after a single custom-property edit fell from 360.03 to 217.44 s. [Timing breakdown](docs/assembly-performance.zh-CN.md) |
| Can an assembly rebuild and still interfere? | Changing a bushing from Ø20 to Ø20.4 mm produced zero mate errors and [four new overlaps](docs/bushing.svg). |
| Which edit caused the clash? | A spacer grew from 10 to 10.4 mm and its bore from Ø6 to Ø6.2 mm. The new 172.22 mm³ overlap remained when the bore was restored and vanished when thickness was restored. [Trial fits](README.zh-CN.md#逐项排查尺寸) |
| Can a mate drive motion? | A 17-tooth gear turned −40° and its 136-tooth mate turned +5°. This checks the mate ratio. [Feature and motion tests](docs/benchmarks-v1.1.0-beta.1.zh-CN.md) |
| What needs checking before fabrication? | `fab-pack` groups drawings, STEP, DXF, STL and purchased items by material and part type. Check configurations, quantities, omitted parts, table placement and balloons before release. [Export guide](README.zh-CN.md#出图和导出) |

## Quick Start

Use **Windows x64**, **SOLIDWORKS 2024** (tested on SP5.0) and **Python 3.12** with the `py` launcher. Use the prebuilt release or [compile the native engine](CONTRIBUTING.md#从源码编译) before running these commands.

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

### Connect MCP (Claude Code / Codex / Cursor)

Merge the following entry into your client's `mcpServers` configuration and adjust the executable path. On `main`, this configuration exposes **23 read-only tools**. Omit `--assembly-only` for the full set of **44 read-only tools**, including `step_check`. Use the CLI for writes and exports.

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

For example, ask the agent to run this query. *"Use `assembly_list` to locate `robot01`, group all Bushing instances by subassembly, and list their direct mates and static interferences."*

<details>
<summary>Offline check of bundled interference attribution data (no SolidWorks required)</summary>

Use Python 3.12 to inspect both controls.

```powershell
$r = .\swmodel.cmd examples --job make-704652985be796408ef9 | ConvertFrom-Json
$r.evidence_detail.controls | Format-Table restore, back_to_mm, still_added_or_increased_count
```

</details>

---

<details>
<summary>Related CAD tools</summary>

[wzyn20051216/solidworks-automation-skill](https://github.com/wzyn20051216/solidworks-automation-skill) · [delancy827/solidworks-skills](https://github.com/delancy827/solidworks-skills) · [Haruhi764/OmniSolidWorks-Skill](https://github.com/Haruhi764/OmniSolidWorks-Skill) · [alisamsam/Solidworks-MCP](https://github.com/alisamsam/Solidworks-MCP)

[vespo92/SolidworksMCP-TS](https://github.com/vespo92/SolidworksMCP-TS) · [andrewbartels1/SolidworksMCP-python](https://github.com/andrewbartels1/SolidworksMCP-python) · [hjbaard/SolidWorks-MCP](https://github.com/hjbaard/SolidWorks-MCP)

</details>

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
