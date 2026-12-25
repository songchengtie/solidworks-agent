# Changelog

All notable changes to **SwJob** are documented here.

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
