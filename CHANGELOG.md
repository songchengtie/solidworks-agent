# 更新日志

[中文首页](README.md) · [使用指南](README.zh-CN.md) · [所有发行版](https://github.com/songchengtie/solidworks-agent/releases)

## 尚未发布

- 若 SOLIDWORKS 启动时的工作目录已失效，作业会在切换目录前停止，报告 `initial_working_directory_unavailable`。在 SOLIDWORKS 中打开有效目录下的文件后重试。执行后无法恢复原目录时，`working_directory_restore_failed` 会保留已完成的复开检查，作业仍需复核。

## [v1.4.0](https://github.com/songchengtie/solidworks-agent/releases/tag/v1.4.0) · 2026-12-30

- `drawing_sheet` 新增可选的 `dimensions`。用 [孔组标注](docs/hole-chains.md) 在矩形板视图上分边标出一到两组孔的定位、孔距、孔径和沉头。原有任务的模型尺寸导入方式保持不变。
- 新尺寸关联到零件投影边。导出前重建，核对所属视图、名义值、上下偏差和悬空状态。未指定的偏差不自动填值，首段的定位偏差不沿孔距累加。
- 孔排与尺寸线布置改编自 solidworks-drawing-skill，见 [MIT 声明](docs/third-party/hole-chains-MIT.txt)。

## [v1.3.1](https://github.com/songchengtie/solidworks-agent/releases/tag/v1.3.1) · 2026-12-28

- 修复多件装配全部固定、零配合仍能通过验收的问题。新建装配时，所有实例必须通过配合连通。可固定基准件，也可保留转动或滑动自由度。
- 编辑旧装配时，新增组件需要接入保留的组件。生产模式在保存前和独立复开后检查新增配合的启用状态及实际引用的实例。
- 旧的纯坐标建装清单需要补充配合。已有文件仍可只读检查。[配合检查与错误处理](docs/mate-coverage.md)

## [v1.3.0](https://github.com/songchengtie/solidworks-agent/releases/tag/v1.3.0) · 2026-12-28

- `asm collect` 在一次 SOLIDWORKS 会话中采集整装干涉、零件外形和指定零件对的测量结果。可按干涉区域查体积与形心，对比改型前后的局部读数及待核项。
- `asm candidates --scan-only` 筛出整装已报交叠、局部还没测过的空间候选。`--coverage` 区分可补测、受阻、未定、待核和已分类。预检保留 `Maß` 与 `Mass` 这类不同的 Windows 路径。[筛选示例](docs/candidate-coverage.md)
- `step-check` 用原生装配和 BOM 核对 STEP 安装位、姿态、实体数及体积，单列游离面和壳。需另装 `cadquery-ocp`。
- Windows 包加入 `SwJob.Tools.exe`。用 `sketch-evidence` 查看草图状态和试改记录，用 `compare-pairs` 对比测量，用 `pair-plan` 规划补测。[命令与示例](docs/native-tools.md)
- 修复增量采集时的配合缓存失效、配置导出和工程图表格定位问题，改进反馈草稿脱敏。随包附[25 套装配实测与逐套数据](docs/national-assembly-benchmark.zh-CN.md)。

## [v1.2.1](https://github.com/songchengtie/solidworks-agent/releases/tag/v1.2.1) · 2026-12-26

- 新增主动 Issue / PR 提交引导与离线脱敏草稿工具（`app/feedback.py`，入口 `swmodel.cmd feedback` / `swjob.cmd feedback`）。
  - 新增 `AGENTS.md`（及 `CLAUDE.md` 引用）并在 `server6.py`、`swai.py` 的 MCP instructions 中加入主动引导规范：遇脚手架缺陷或本地修复后主动提示提交 Issue/PR，需经用户确认，严禁上传涉密模型。
  - C# 运行时（`Common.cs` / `Program.cs` / `Brief.cs`）与 Python 入口（`portal.py` / `entry.py` / `swai.py` / `show.py`）仅在 `needs_review` 或非预期内部异常时附带结构化 `feedback` 字段与单行 stderr 提示，常规参数校验错误不打扰；支持 `SWJOB_NO_FEEDBACK_HINT=1` 关闭。
  - `feedback` 支持 `--job` 脱敏异常摘要、`--redact` 自定义脱敏词、`--pr` 变更文件扫描与 CAD 扩展名预警；新增 `app/tests/test_feedback.py` 离线回归测试。
- 修复公开仓库中 `Common.cs` 的 `LegacyLock` 默认路径与 `swai.py` 的 `HOME` 默认路径，恢复为跨环境通用默认值（`<SWJOB_HOME>\.sw_lock` 与 `<LOCALAPPDATA>\SwJob\ai`）。

## 文档更新 · 2026-12-26

中文设为仓库首页，补充轴套干涉实例、装配采集、MCP 配置、问题反馈和贡献指南。修正旧版示例遗漏的源目录和配置名，按 v1.2.0 实际返回结果列出 21 个只读装配工具。程序和发行包保持 v1.2.0。

## [v1.2.0](https://github.com/songchengtie/solidworks-agent/releases/tag/v1.2.0) · 2026-12-26

- 修复 GB A1 工程图里有图框却没有投影视图的问题。后台导出 PNG 时恢复图形显示，减少误报人工接管的情况。
- 创建视图后重新应用图纸比例，标题栏和使用整张图比例的视图保持一致。
- 修复旋转轮廓端点被重复标注的问题，调整大圆弧和同心圆弧的约束。
- 调整尺寸回读容差，在执行建模前检查相交或重复的圆。
- 在 SOLIDWORKS 2024 SP5.0 上复测 4 个零件和一套 33 实例装配。A1 图纸的 4 个视图均检出投影边线，导出 3 张 PNG。离线检查通过 202 项。

## [v1.1.0-beta.1](https://github.com/songchengtie/solidworks-agent/releases/tag/v1.1.0-beta.1) · 2026-12-25

首个公开测试版。统一命令行入口，支持零件与装配建模、大装配增量采集、国标工程图和加工包。查看[装配实测](docs/benchmarks-v1.1.0-beta.1.zh-CN.md)和[国赛真题盲测](docs/exam15-blind-benchmark.zh-CN.md)。

---

## Technical notes in English

## Unreleased

- If the initial SOLIDWORKS folder is unavailable, the job stops before switching directories with `initial_working_directory_unavailable`. Open a file in a valid folder in SOLIDWORKS and retry. If restoration fails after the task, `working_directory_restore_failed` preserves completed reopen checks and keeps the job under review.

## [v1.4.0](https://github.com/songchengtie/solidworks-agent/releases/tag/v1.4.0) · 2026-12-30

- Added optional `dimensions` to `drawing_sheet`. [Plan hole dimensions](docs/hole-chains.md#english) for one or two rectangular patterns, including offsets, pitches, diameters and countersinks. Existing jobs keep their model import behavior.
- Native dimensions attach to projected part edges. The export checks each rebuilt dimension for view ownership, nominal value, deviations and dangling references. Unspecified deviations stay unset. An offset tolerance is never copied to each pitch.
- Adapted hole rows and dimension placement from solidworks-drawing-skill. See the [MIT notice](docs/third-party/hole-chains-MIT.txt).

## [v1.3.1](https://github.com/songchengtie/solidworks-agent/releases/tag/v1.3.1) · 2026-12-28

- Fixed acceptance of all-fixed, mate-free assemblies. New multi-component assemblies must connect every occurrence through mates. A fixed base and intended rotation or sliding remain supported.
- When editing an assembly, connect new components to the retained assembly. Production jobs check that new mates are active and reference the intended occurrences before saving and after an independent reopen.
- Add mates to existing coordinate-only build plans. Read-only inspection of existing files remains available. [Mate checks and errors](docs/mate-coverage.md)

## [v1.3.0](https://github.com/songchengtie/solidworks-agent/releases/tag/v1.3.0) · 2026-12-28

- `asm collect` captures an assembly interference scan, part geometry and selected pair measurements in one SOLIDWORKS session. Inspect region volumes and centroids, then compare local readings and unresolved checks across revisions.
- `asm candidates --scan-only` lists spatial candidates with a scan hit and no local measurement. `--coverage` distinguishes unmeasured, blocked, unknown, review and classified pairs. Preflight keeps distinct Windows paths such as `Maß` and `Mass` separate. [Filter examples](docs/candidate-coverage.md)
- `step-check` checks STEP occurrences, poses, solid counts and volumes against the native assembly and BOM. It reports free faces and shells separately. Install `cadquery-ocp` for this feature.
- The Windows package includes `SwJob.Tools.exe`. Inspect sketch status and dimension trials with `sketch-evidence`, compare readings with `compare-pairs` and plan follow-up measurements with `pair-plan`. [Commands and examples](docs/native-tools.md)
- Fixed mate cache invalidation during incremental capture, configuration exports and drawing table placement. Improved feedback redaction. The package includes the [25-assembly study and per-case data](docs/national-assembly-benchmark.zh-CN.md).

## [v1.2.1] - 2026-12-26

### Added
- Proactive Issue & PR submission guidance and offline sanitized draft generator (`app/feedback.py`, exposed via `swmodel.cmd feedback` and `swjob.cmd feedback`).
- `AGENTS.md` (with `CLAUDE.md`) and updated MCP server instructions in `server6.py` and `swai.py`, guiding agents to ask before filing sanitized Issues or PRs without ever uploading confidential CAD files.
- Targeted runtime `feedback` JSON hints and single-line `stderr` notices on `needs_review` and unexpected C#/Python failures (`SWJOB_NO_FEEDBACK_HINT=1` disables hints; routine validation errors stay quiet).
- Offline unit tests in `app/tests/test_feedback.py`.

### Fixed
- Restored portable public defaults in `Common.cs` (`LegacyLock` → `<SWJOB_HOME>\.sw_lock`) and `swai.py` (`HOME` → `<LOCALAPPDATA>\SwJob\ai`).

## [v1.2.0] - 2026-12-26

Fixes all 5 defects exposed by the full 15th National CAD Competition blind exam (`v1.1.0-beta.1`), verified live on SOLIDWORKS 2024 SP5.0 (`32.5.0.0048`).

### Fixed
- **P0 — Blank 2D Drawing Views (`gb_a1.drwdot`), Blank 3D PNG Exports & False `taken_over` under `SWJOB_ALLOW_FRAME=1`**:
  - `DrawingSheet.cs`: Root-caused blank A1 PDF/DWG views to SOLIDWORKS 2024's built-in `gb_a1.drwdot` opening in **Edit Sheet Format** mode (`drw.GetEditSheet() == false`), which hides all views and balloons during export. Forced `drw.EditSheet()` after `NewDocument` and before export; applied explicit high-quality HLR (`SetDisplayMode4(false, dmode, false, true, true)`, supporting `display_mode`: `hlr`/`hlv`/`wireframe`/`shaded`/`shaded_edges`); added `edge_count > 0` hard verification gate (`GetPolylines7` + `GetVisibleEntityCount2`) with automatic non-activating background graphics-frame retry.
  - `Export.cs`: Automatically enters a non-activating background graphics frame (`SW_SHOWNOACTIVATE` + `SetWindowPos(HWND_BOTTOM, 40, 40, 1280, 800, SWP_NOACTIVATE|SWP_SHOWWINDOW)`, maximized MDI `FrameState=1`, `EnableGraphicsUpdate=true`, `WM_PAINT` pump) whenever `export` includes PNG `views`, restoring `KeepInvisible` afterward and recording PNG `width`/`height` in the report.
  - `Batch.cs`, `Host.cs`, `Assembly.cs`, `BuildPart.cs`: Distinguished SolidWorks-initiated `UserControl=true` from genuine human takeover using `GetLastInputInfo` + `GetForegroundWindow` PID checks (`ReclaimControl` / `IsSwForeground`), eliminating false `taken_over` errors under both auto graphics-frame mode and explicit `SWJOB_ALLOW_FRAME=1`.
- **P1-A — `Contours()` Missing from `placedIds`**:
  - `Profiles.cs`: Recorded all contour (and slot) endpoint IDs into shared `placedIds` so `revolve` + `contours` sharing `centerline` endpoints no longer emits duplicate `DriveLength` constraints.
- **P1-B — `DrawingSheet.cs` `sheet_scale` Overwritten by First-View Auto-Scaling**:
  - `DrawingSheet.cs`: Re-applied `sheet.SetProperties2` + `sheet.SetScale(sc[0], sc[1], true, true)` **after** view creation (preventing `CreateDrawViewFromModelView3` auto-scaling from overriding `sheet_scale` and title-block `$PRP:"SW-Sheet Scale"`), enforced `vw.UseSheetScale = 1` on non-overridden views, and reported `sheet_scale_actual` + per-view `use_sheet_scale` and `edge_count`.
- **P2-A — `Contours()` Large-Angle & Concentric Arc Constraint Stability**:
  - `Profiles.cs`: Moved radial dimension click point outward along the exact arc midpoint (`1.25r`) with clean fallback (`TryDrive`) to 1-DOF perpendicular-bisector center locking; directly locked center 1-DOF for major arcs (`>270°`), semicircles, and short chords; tracked `lockedCenters` within the active sketch and reduced subsequent concentric-arc endpoints to 1-DOF tangent constraints (`2+2+1=5 DOF`, preventing `6>5` over-constraint on 347° C-rings and dual-arc flanges).
- **P2-B — `Drive()` Tolerance & Offline Overlapping-Circle Pre-Check**:
  - `Profiles.cs`: Relaxed `Drive()`/`DriveLength()` read-back tolerance from `1e-8 m` to `1e-6 m` (`0.001 mm`).
  - `BuildPart.cs`: Added offline `CheckCircles()` validation (`overlapping_circles`) for intersecting or duplicate circles in the same sketch (including `loft` sections) while permitting concentric rings and disjoint circles.

### Verified
- **202/202** offline regression checks passing (`offline.py` 72, `offline_native.py` 73, `offline_migration.py` 31, `profile_mode.py` 2, `unittest` 24, `ruff` 0 errors; `/warn:4 /warnaserror+` zero warnings).
- **Live SW 2024 SP5.0**: 4/4 P1/P2 part repro cases (`Part15` exact & 4-dec rounded revolve+contours, `Part11` 347° C-ring, `Part1` R109.5 dual-arc flange) `verification="verified"` with `bodies=1, status=3, fixed=0`; 33-instance 15th-exam `JJ.SLDASM` A1 `1:1` `ZPTZ.pdf`/`dwg`/`SLDDRW` visually verified with crisp HLR edges across all 4 views (`193/123/133/263` edges), 17 auto-balloons, 30-row BOM, title block `1:1`, and 3 crisp `734×666` 3D PNGs; explicit `SWJOB_ALLOW_FRAME=1` passed with zero false `taken_over` and `options_after == [True, True, False]`.

## [v1.1.0-beta.1] - 2026-12-25

First public Beta release of the unified in-process SolidWorks 2024 automation scaffold (`app/`).

### Added
- **Phase 1 — Large Assembly Engineering & Session Consolidation**:
  - Recursive nested subdirectory support with longest relative-path suffix disambiguation (`RunContext.TryFindInWork`) for backup folders with duplicate filenames.
  - Lightweight assembly fallback resolution (`SetSuppression2(3)`) when `ResolveAllLightWeightComponents(false)` returns `swResolveNotPerformed` (`lightweight_left=0` verified on 201-file / 1,042-instance quadruped assembly).
  - Single-manifest 2-cold-start merge (`WriteProofs` + `steps-write.json` + `OpenReadCached` with COM liveness check) running trailing read-only ops inside the independent cold-reopen session.
  - DXF education watermark stripping (`StripDxfTextEntities`) and automatic largest-planar-face selection (`ExportToDWG2(action=2)`) for non-sheet-metal plates.
- **Phase 2 — Parametric Part Features, Advanced Mates & Incremental Large-Assembly Recapture**:
  - True incremental partial recapture (`swmodel.cmd asm capture-incremental` + `trace` `base_trace`): zero-COM reuse of unchanged part records and whole subassembly mate groups (**1.66×** total speedup / **12.15×** feature-scan speedup on 207-file / 1,840-instance / 3,994-mate assembly).
  - 16 `build_part` feature kinds with hard `status=3, fixed=0` sketch gate: added tilted reference planes (`tilt_axis`/`tilt_angle_deg`), straight & arc `slots`, mixed line+arc `contours`, 1D/2D `linear_pattern`, `mirror`, `shell` (`open_faces`), `counterbore`, `countersink`, `helix_sweep`, solid/thin `loft`, hollow/solid `pipe_sweep`, and `face_edges` for `fillet`/`chamfer`.
  - 13 native assembly mate types: added `width`, `symmetric` (part face or `assembly_plane`), `limit_distance`, `limit_angle`; extended `gear` mate to imported cylindrical `face` entities; added `turn` `method: "angle"` for exact gear-ratio verification (verified 17T:136T `-40° → +5.000000°`).
- **Phase 3 — 2D GB Drawings & Robotics Fabrication Packs**:
  - `drawing_sheet` (`swjob.cmd sheet`): GB templates, 1st-angle projection, model/projected/section views (`exclude_parts`), assembly BOM + auto-balloons, technical notes, OS-level `FileAttributes.ReadOnly` guard around `SaveAs3`.
  - `fab_pack` (`swjob.cmd fab-pack`): single-session read-only material/filename fabrication sorting (`CNC Al`, `Steel`, `Carbon/FR4 Plate`, `3D Print`, `COTS`) + `加工BOM汇总.csv` + `fab_manifest.json`.
- **Benchmarks & Blind Verification**:
  - 198/198 offline regression checks passing (`ruff` 0 errors, `/warn:4 /warnaserror+`).
  - Full blind 15th National CAD Competition Exam A benchmark (29/29 parts verified, `+1.78%` aggregate volume error across 23 official reference parts in 57m 43s).

### Known Issues (Tracked for v1.2)
- Headless `KeepInvisible=true` leaves 2D drawing view projection lines and 3D PNG exports blank; `SWJOB_ALLOW_FRAME=1` triggers false `taken_over` in `Batch.Guard()`.
- `Contours()` vertices are not yet appended to `placedIds` for shared `revolve` centerlines.
- `DrawingSheet.cs` `sheet_scale` does not yet force-override `.drwdot` default view scale on child views.
- Large-angle (>300°) arc radial constraints in `Contours()` and `1e-8 m` `Drive()` tolerance need relaxation.
