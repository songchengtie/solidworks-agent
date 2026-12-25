# Changelog

All notable changes to **SolidWorks Agent** (`swjob`) are documented here.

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
