"""Offline regression checks for the native migration surface.

These checks validate manifest contracts and Python builders only. They do not
claim that SolidWorks created the mates or replacement. A live SolidWorks
fixture is still required for that evidence.
"""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import subprocess
import tempfile
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from swplan import Job


POSE = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0]


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--exe", type=Path,
                        default=Path(__file__).resolve().parents[1] / "bin/swjob.exe")
    args = parser.parse_args()
    exe = str(args.exe.resolve(strict=True))
    checks: list[str] = []

    with tempfile.TemporaryDirectory(prefix="swjob-migration-") as raw:
        root = Path(raw)
        source = root / "source"
        source.mkdir()
        for name in ("A.SLDASM", "A.SLDPRT", "B.SLDPRT", "R.SLDPRT", "N.SLDPRT"):
            (source / name).write_bytes(b"offline migration fixture")
        env = dict(os.environ, SWJOB_HOME=str(root / "out"),
                   SWLIB_LOCK_FILE=str(root / "sw.lock"), SWJOB_OFFLINE_ONLY="1")

        def run(label: str, data: dict) -> dict:
            manifest = root / (label + ".json")
            manifest.write_text(json.dumps(data, ensure_ascii=False), encoding="utf-8")
            child = subprocess.run([exe, "plan", str(manifest), "--json"],
                                   capture_output=True, env=env, timeout=20)
            payload = json.loads(child.stdout.decode("utf-8-sig"))
            if child.returncode != 0 or payload.get("state") == "rejected":
                raise AssertionError((label, child.returncode, payload,
                                      child.stderr.decode(errors="replace")[-400:]))
            checks.append(label)
            return payload

        def reject(label: str, data: dict, code: str) -> None:
            manifest = root / (label + ".json")
            manifest.write_text(json.dumps(data, ensure_ascii=False), encoding="utf-8")
            child = subprocess.run([exe, "plan", str(manifest), "--json"],
                                   capture_output=True, env=env, timeout=20)
            payload = json.loads(child.stdout.decode("utf-8-sig"))
            if child.returncode != 2 or payload.get("state") != "rejected" or \
                    payload.get("error", {}).get("code") != code:
                raise AssertionError((label, child.returncode, payload))
            checks.append(label)

        # The test only exercises validation. Pin the explicit direct adapter so
        # it remains runnable on machines without the in-process adapter.
        base = dict(schema=1, id="migration", engine="direct",
                    source=str(source), units="mm-deg")
        bind = [
            dict(key="gear_a", name="A-1", file="A.SLDPRT", config="Default", pose=POSE),
            dict(key="gear_b", name="B-1", file="B.SLDPRT", config="Default", pose=POSE),
            dict(key="rack", name="R-1", file="R.SLDPRT", config="Default", pose=POSE),
            dict(key="pinion", name="N-1", file="N.SLDPRT", config="Default", pose=POSE),
        ]
        gear = Job.gear_mate(
            "gear_link", Job.edge_circle("gear_a", [0, 0, 0], [0, 0, 1], 10, [10, 0, 0]),
            Job.edge_circle("gear_b", [20, 0, 0], [0, 0, 1], 5, [25, 0, 0]), 2, 1)
        rack = Job.rack_pinion_mate(
            "rack_link", Job.edge_line("rack", [0, 0, 0], [1, 0, 0], [0, 0, 0]),
            Job.face_cylinder("pinion", [0, 0, 0], [0, 0, 1], 5,
                              [5, 0, 0]), 10)
        run("gear_rack", dict(base, id="gear-rack", steps=[dict(
            op="assembly", file="A.SLDASM", config="Default",
            before=dict(components=4, mates=0), after=dict(components=4, mates=2),
            bind=bind, mates=[gear, rack])]))

        run("replace_existing", dict(base, id="replace-existing", steps=[dict(
            op="assembly", file="A.SLDASM", config="Default",
            before=dict(components=1, mates=0), after=dict(components=1, mates=0),
            replace=[dict(name="Existing-1", file="N.SLDPRT", config="Default",
                          installation="moving")])]))

        run("motion", dict(base, id="motion", steps=[dict(
            op="assembly", file="A.SLDASM", config="Default",
            before=dict(components=1, mates=0), after=dict(components=1, mates=0),
            motion={"delta": [1, 0, 0], "except": []})]))

        bad = dict(base, id="replace-removed", steps=[dict(
            op="assembly", file="A.SLDASM", config="Default",
            before=dict(components=1, mates=0), after=dict(components=0, mates=0),
            remove=[dict(name="Existing-1", file="A.SLDPRT", config="Default")],
            replace=[dict(name="Existing-1", file="N.SLDPRT", config="Default")])])
        reject("replace_removed", bad, "replace_removed")
        duplicate = dict(base, id="duplicate-replace", steps=[dict(
            op="assembly", file="A.SLDASM", config="Default",
            before=dict(components=1, mates=0), after=dict(components=1, mates=0),
            replace=[dict(name="Existing-1", file="N.SLDPRT", config="Default"),
                     dict(name="Existing-1", file="R.SLDPRT", config="Default")])])
        reject("duplicate_replace", duplicate, "duplicate_component")

        builder = Job("builder", source)
        builder.assembly("A.SLDASM", "Default", before=(1, 0), after=(1, 0))
        builder.replace_component("Existing-1", "N.SLDPRT", "Default")
        replacement = builder.data["steps"][0]["replace"][0]
        if replacement["name"] != "Existing-1" or replacement["file"] != "N.SLDPRT":
            raise AssertionError(replacement)
        if Job.gear_mate("g", {"key": "a"}, {"key": "b"}, 1, 2)["kind"] != "gear":
            raise AssertionError("gear helper")
        sketch = Job.sketch_circle("gear_a", "草图3", [0, 1], 21)
        if sketch != {"key": "gear_a", "entity": "sketch_segment", "feature": "草图3",
                     "segment_id": [0, 1], "radius": 21}:
            raise AssertionError("sketch circle helper")
        if Job.rack_pinion_mate("r", {"key": "a"}, {"key": "b"}, 5)["kind"] != "rack_pinion":
            raise AssertionError("rack helper")
        if Job.face_cylinder("f", [0, 0, 0], [0, 0, 1], 5, [5, 0, 0])["inner"]:
            raise AssertionError("cylinder helper")
        if Job.parallel_mate("p", {"key": "a"}, {"key": "b"})["kind"] != "parallel":
            raise AssertionError("parallel helper")
        if Job.perpendicular_mate("pp", {"key": "a"}, {"key": "b"})["kind"] != "perpendicular":
            raise AssertionError("perpendicular helper")
        if Job.angle_mate("an", {"key": "a"}, {"key": "b"}, 45)["angle_deg"] != 45:
            raise AssertionError("angle helper")
        if Job.tangent_mate("tg", {"key": "a"}, {"key": "b"})["kind"] != "tangent":
            raise AssertionError("tangent helper")
        checks.append("python_helpers")

        # Extended standard mates: parallel, perpendicular, angle, tangent
        ext_mates = [
            Job.parallel_mate("par1", Job.face_plane("gear_a", [0, 0, 1], [0, 0, 0]),
                              Job.face_plane("gear_b", [0, 0, -1], [0, 0, 10])),
            Job.perpendicular_mate("perp1", Job.face_plane("gear_a", [0, 0, 1], [0, 0, 0]),
                                   Job.face_plane("rack", [1, 0, 0], [0, 0, 0])),
            Job.angle_mate("ang1", Job.face_plane("gear_a", [0, 0, 1], [0, 0, 0]),
                           Job.face_plane("pinion", [0, 0.70710678, 0.70710678], [0, 0, 0]), 45),
            Job.tangent_mate("tan1", Job.face_cylinder("pinion", [0, 0, 0], [0, 0, 1], 5, [5, 0, 0]),
                             Job.face_plane("rack", [1, 0, 0], [5, 0, 0])),
        ]
        run("extended_mates", dict(base, id="ext-mates", steps=[dict(
            op="assembly", file="A.SLDASM", config="Default",
            before=dict(components=4, mates=0), after=dict(components=4, mates=4),
            bind=bind, mates=ext_mates,
            fix=["A-1"], float=["B-1"], suppress=["R-1"], unsuppress=["N-1"])]))

        reject("state_conflict", dict(base, id="state-conflict", steps=[dict(
            op="assembly", file="A.SLDASM", config="Default",
            before=dict(components=1, mates=0), after=dict(components=1, mates=0),
            fix=["A-1"], float=["A-1"])]), "state_conflict")

        reject("bad_angle", dict(base, id="bad-angle", steps=[dict(
            op="assembly", file="A.SLDASM", config="Default",
            before=dict(components=2, mates=0), after=dict(components=2, mates=1),
            bind=bind[:2], mates=[Job.angle_mate(
                "ang_bad", Job.face_plane("gear_a", [0, 0, 1], [0, 0, 0]),
                Job.face_plane("gear_b", [0, 0, 1], [0, 0, 5]), 45)])]), "angle_faces")

        # Export & props & part material contracts
        exp = run("export_asm", dict(base, id="export-asm", steps=[dict(
            op="export", file="A.SLDASM", config="Default",
            formats=["step", "stl", "mass", "bom"],
            views=[dict(name="iso_view", view="iso", hide=["B-1"],
                        section=dict(plane="前视基准面", offset_mm=0, reverse=False))],
            parts=[dict(file="A.SLDPRT", config="Default", formats=["stl", "mass"])],
            out_dir=str(root / "exports_out"))]))
        if exp["cold_reopen"] or exp["planned_writes"]:
            raise AssertionError(("export should be read-only", exp))

        reject("export_bom_part", dict(base, id="export-bom-part", steps=[dict(
            op="export", file="A.SLDPRT", config="Default", formats=["bom"])]), "bom_require_assembly")

        deliver = dict(op="export", file="A.SLDASM", formats=["step"])
        component = dict(file="A.SLDPRT", config="c1", formats=["step"])
        reject("copy_into_input", dict(base, steps=[dict(deliver, out_dir=str(source))]), "source_output")
        reject("copy_below_input", dict(base, steps=[dict(deliver, out_dir=str(source / "tmp1"))]), "source_output")
        reject("copy_job_evidence", dict(base, steps=[dict(deliver, out_dir=str(root / "out" / "jobs" / "A"))]),
               "private_output")
        run("copy_sibling", dict(base, steps=[dict(deliver, out_dir=str(root / "source-other"))]))
        run("export_multiple_configs", dict(base, steps=[dict(
            deliver, parts=[component, dict(component, config="c2")])]))
        reject("copy_repeated", dict(base, steps=[deliver, deliver]), "duplicate_export")
        reject("export_duplicate_format", dict(base, steps=[dict(deliver, formats=["stl", "STL"])]),
               "duplicate_format")
        reject("export_duplicate_part", dict(base, steps=[dict(deliver, parts=[component, component])]),
               "duplicate_export_part")
        reject("export_wrong_part", dict(base, steps=[dict(deliver, parts=[dict(component, file="A.SLDASM")])]),
               "expected_part")
        reject("export_blank_hide", dict(base, steps=[dict(deliver, views=[dict(name="v", hide=[" "])])]),
               "bad_exclusion")

        pr_read = run("props_read", dict(base, id="props-read", steps=[dict(
            op="props", file="A.SLDPRT", config="Default")]))
        if pr_read["cold_reopen"] or pr_read["planned_writes"]:
            raise AssertionError(("props read should be read-only", pr_read))

        pr_write = run("props_write", dict(base, id="props-write", steps=[dict(
            op="props", file="A.SLDPRT", config="Default", prop_config="",
            set=[dict(name="代号", value="TEST-001", type=30)], delete=["旧属性"])]))
        if not pr_write["cold_reopen"] or pr_write["planned_writes"] != ["A.SLDPRT"]:
            raise AssertionError(("props write should require cold_reopen", pr_write))

        reject("props_conflict", dict(base, id="props-conflict", steps=[dict(
            op="props", file="A.SLDPRT", config="Default",
            set=[dict(name="代号", value="X")], delete=["代号"])]), "prop_conflict")

        part_mat = run("part_material", dict(base, id="part-mat", steps=[dict(
            op="part", file="A.SLDPRT", config="Default",
            database="solidworks materials", material="碳纤维板 3K")]))
        if not part_mat["cold_reopen"] or part_mat["planned_writes"] != ["A.SLDPRT"]:
            raise AssertionError(("part material should be write op", part_mat))

        # Phase 1: nested subdirectories, rebuild modes, strip_dxf_watermark,
        # equal_spacing on circular_pattern, and write + trailing read-only merge
        sub_source = root / "nested_src"
        (sub_source / "sub" / "deep").mkdir(parents=True)
        (sub_source / "Root.SLDASM").write_bytes(b"root asm")
        (sub_source / "sub" / "Arm.SLDASM").write_bytes(b"arm asm")
        (sub_source / "sub" / "deep" / "Link.SLDPRT").write_bytes(b"link prt")
        nested_base = dict(schema=1, id="nested", engine="direct",
                           source=str(sub_source), units="mm-deg")
        nested_plan = run("nested_subdirs", dict(nested_base, id="nested-exp", steps=[
            dict(op="export", file="Root.SLDASM", config="Default",
                 rebuild="auto", strip_dxf_watermark=True,
                 formats=["step", "dxf", "mass", "bom"],
                 parts=[dict(file="sub/deep/Link.SLDPRT", config="Default", formats=["dxf"])]),
            dict(op="trace", file="Root.SLDASM", config="Default",
                 all_loaded=True, mates=True, rebuild="none"),
            dict(op="clash", file="Root.SLDASM", config="Default", rebuild="auto"),
            dict(op="shape", file="Root.SLDASM", config="Default", rebuild="none"),
        ]))
        if nested_plan["files"] != 3 or nested_plan["cold_reopen"]:
            raise AssertionError(("nested_subdirs mismatch", nested_plan))

        reject("bad_rebuild", dict(nested_base, id="bad-rb", steps=[
            dict(op="export", file="Root.SLDASM", config="Default",
                 rebuild="invalid", formats=["mass"]),
        ]), "bad_rebuild")

        # Write + trailing read-only pipeline (merged into 2 sessions: write + cold verify/read)
        tpl = root / "Part.prtdot"
        tpl.write_bytes(b"fake prtdot")
        import hashlib
        tpl_sha = hashlib.sha256(tpl.read_bytes()).hexdigest()
        asmtpl = root / "Asm.asmdot"
        asmtpl.write_bytes(b"fake asmdot")
        asmtpl_sha = hashlib.sha256(asmtpl.read_bytes()).hexdigest()
        merged = run("write_plus_readonly_merge", dict(base, id="merged-pipe", steps=[
            dict(op="build_part", file="NewPart.SLDPRT", config="默认",
                 origin="test", template=str(tpl), template_sha256=tpl_sha,
                 database="solidworks materials", material="6061 合金",
                 expect=dict(sketches=2),
                 features=[
                     dict(title="主体", kind="boss", axis="z", lo=0, hi=10,
                          polygons=[], circles=[[0, 0, 20]]),
                     dict(title="孔", kind="cut", axis="z", lo=0, hi=10,
                          polygons=[], circles=[[12, 0, 2]]),
                     dict(title="周向孔", kind="circular_pattern", axis="z",
                          seed="孔", count=6, pattern_angle_deg=360, equal_spacing=True),
                 ]),
            dict(op="assembly_create", file="NewAsm.SLDASM", config="默认",
                 template=str(asmtpl), template_sha256=asmtpl_sha,
                 parts=[dict(key="p1", file="NewPart.SLDPRT", config="默认", pose=POSE, fixed=True)],
                 mates=[]),
            dict(op="trace", file="NewAsm.SLDASM", config="默认", all_loaded=True, mates=True, rebuild="auto"),
            dict(op="clash", file="NewAsm.SLDASM", config="默认", rebuild="none"),
            dict(op="shape", file="NewAsm.SLDASM", config="默认", rebuild="none"),
            dict(op="export", file="NewAsm.SLDASM", config="默认", formats=["mass", "bom"], rebuild="none"),
        ]))
        if not merged["cold_reopen"] or merged["planned_writes"] != ["NewPart.SLDPRT", "NewAsm.SLDASM"]:
            raise AssertionError(("merged pipeline mismatch", merged))

        # Instance connectivity is separate from full restraint and file identity.
        def parts(count):
            return [dict(key=f"p{i}", file="A.SLDPRT", config="Default", pose=POSE, fixed=(i == 0))
                    for i in range(count)]

        def face(i):
            return dict(key=f"p{i}", normal=[0, 0, 1], witness=[0, 0, 0])

        def pair(i, j):
            return dict(name=f"m{i}-{j}", kind="parallel", a=face(i), b=face(j))

        def creation(items, **options):
            step = dict(op="assembly_create", file="NewAsm.SLDASM", template=str(asmtpl),
                        template_sha256=asmtpl_sha, parts=items, **options)
            return dict(base, steps=[step])

        fixed = [dict(x, fixed=True) for x in parts(33)]
        reject("all_fixed_33", creation(fixed, mates=[], after=dict(components=33, mates=0)),
               "assembly_mates_required")
        reject("poses_without_counts", creation(parts(2)), "assembly_mates_required")
        reject("all_float_empty", creation([dict(x, fixed=False) for x in parts(2)], mates=[]),
               "assembly_mates_required")
        reject("all_fixed_with_link", creation(fixed[:2], mates=[pair(0, 1)]), "assembly_all_fixed")
        reject("token_link", creation(parts(33), mates=[pair(0, 1)]), "assembly_disconnected")
        reject("two_islands", creation(parts(4), mates=[pair(0, 1), pair(2, 3)]), "assembly_disconnected")
        reject("unlinked_fixed_base", creation(parts(3), mates=[pair(1, 2)]), "assembly_disconnected")
        run("moving_chain", creation(parts(3), mates=[pair(1, 2), pair(0, 1)]))
        run("floating_pair", creation([dict(x, fixed=False) for x in parts(2)], mates=[pair(0, 1)]))
        run("width_connection", creation(parts(3), mates=[dict(
            name="width", kind="width", width_a=face(0), width_b=face(1), tab_a=face(2), tab_b=face(2))]))
        run("symmetric_third_owner", creation(parts(3), mates=[dict(
            name="sym", kind="symmetric", a=face(0), b=face(1), plane=face(2))]))
        reject("assembly_plane_not_owner", creation(parts(3), mates=[dict(
            name="sym", kind="symmetric", a=face(0), b=face(1), plane={"assembly_plane": "Top"})]),
            "assembly_disconnected")
        edit = dict(op="assembly", file="A.SLDASM", config="Default",
                    before=dict(components=2, mates=1), after=dict(components=4, mates=2),
                    bind=[dict(key="p0", name="A-1", file="A.SLDPRT", config="Default")],
                    insert=[{k: v for k, v in item.items() if k != "fixed"} for item in parts(3)[1:]],
                    mates=[pair(1, 2)])
        reject("insert_island", dict(base, steps=[edit]), "assembly_disconnected")
        run("connected_insert", dict(base, steps=[dict(edit, mates=[pair(1, 2), pair(0, 1)],
                                                       after=dict(components=4, mates=3))]))
        reject("existing_zero_mates", dict(base, steps=[dict(op="assembly", file="A.SLDASM",
               config="Default", before=dict(components=2, mates=0), after=dict(components=2, mates=0))]),
               "assembly_mates_required")

        # Phase 2: new part features (tilted plane, slots, contours, linear_pattern,
        # mirror, shell, counterbore, countersink, helix_sweep), advanced mates
        # (width, symmetric, limit_distance, limit_angle), and base_trace incremental
        base_trace_file = root / "base_trace.json"
        base_trace_file.write_text("{}", encoding="utf-8")
        p2_part = run("phase2_part_features", dict(base, id="p2-part", steps=[
            dict(op="build_part", file="P2Demo.SLDPRT", config="默认",
                 origin="phase2_offline", template=str(tpl), template_sha256=tpl_sha,
                 database="solidworks materials", material="6061 合金",
                 expect=dict(sketches=7),
                 features=[
                     dict(title="主轮廓", kind="boss", axis="z", lo=0, hi=20,
                          contours=[dict(start=[0, 0], segments=[
                              dict(type="line", to=[40, 0]),
                              dict(type="arc", to=[40, 20], center=[40, 10], ccw=True),
                              dict(type="line", to=[0, 20]),
                              dict(type="line", to=[0, 0]),
                          ])]),
                     dict(title="直腰槽与弧腰槽", kind="cut", axis="z", lo=0, hi=20,
                          slots=[
                              dict(kind="straight", p1=[10, 10], p2=[25, 10], width=6),
                              dict(kind="arc", center=[0, 0], radius=30, start_deg=10, end_deg=50, width=5),
                          ]),
                     dict(title="斜孔", kind="cut", axis="z", tilt_axis="y", tilt_angle_deg=15,
                          lo=-20, hi=20, circles=[[15, 10, 4]]),
                     dict(title="线性阵列", kind="linear_pattern", seed="斜孔", axis="x", count=3, spacing=10),
                     dict(title="特征镜向", kind="mirror", plane="y", offset_mm=10, seeds=["斜孔"]),
                     dict(title="抽壳", kind="shell", thickness=2.0, outward=False,
                          open_faces=[dict(normal=[0, 0, 1], witness=[20, 10, 20])]),
                     dict(title="沉头孔", kind="counterbore", axis="z", face_pos=20, dir=-1,
                          centers=[[5, 5]], bore_d=3.4, bore_depth=15, cbore_d=6.2, cbore_depth=3.5),
                     dict(title="埋头孔", kind="countersink", axis="z", face_pos=20, dir=-1,
                          centers=[[35, 15]], bore_d=3.4, bore_depth=15, csink_d=6.8, csink_angle_deg=90),
                     dict(title="螺旋弹簧", kind="helix_sweep", axis="z", lo=20,
                          coil_diameter=12, wire_diameter=1.5, pitch=4, revolutions=3),
                 ]),
        ]))
        if not p2_part["cold_reopen"]:
            raise AssertionError(("p2_part should require cold_reopen", p2_part))

        adv_mates = [
            Job.width_mate(
                "w1",
                Job.face_plane("gear_a", [1, 0, 0], [0, 0, 0]),
                Job.face_plane("gear_a", [-1, 0, 0], [20, 0, 0]),
                Job.face_plane("gear_b", [1, 0, 0], [5, 0, 0]),
                Job.face_plane("gear_b", [-1, 0, 0], [15, 0, 0]),
            ),
            Job.symmetric_mate(
                "sym1",
                Job.face_plane("gear_a", [1, 0, 0], [-10, 0, 0]),
                Job.face_plane("gear_b", [-1, 0, 0], [10, 0, 0]),
                "右视基准面",
            ),
            Job.limit_distance_mate(
                "ld1",
                Job.face_plane("gear_a", [0, 0, 1], [0, 0, 0]),
                Job.face_plane("rack", [0, 0, -1], [0, 0, 10]),
                5, 25, distance=10,
            ),
            Job.limit_angle_mate(
                "la1",
                Job.face_plane("gear_a", [0, 0, 1], [0, 0, 0]),
                Job.face_plane("pinion", [0, 0.70710678, 0.70710678], [0, 0, 0]),
                15, 90, angle_deg=45,
            ),
        ]
        run("phase2_advanced_mates", dict(base, id="p2-mates", steps=[dict(
            op="assembly", file="A.SLDASM", config="Default",
            before=dict(components=4, mates=0), after=dict(components=4, mates=4),
            bind=bind, mates=adv_mates)]))

        run("phase2_incremental_trace", dict(base, id="p2-inc", steps=[dict(
            op="trace", file="A.SLDASM", config="Default",
            all_loaded=True, mates=True, rebuild="auto",
            base_trace=str(base_trace_file))]))

        from incremental6 import source_delta
        d_same = source_delta({k: __import__("hashlib").sha256((source / k).read_bytes()).hexdigest()
                               for k in ("A.SLDASM", "A.SLDPRT", "B.SLDPRT", "R.SLDPRT", "N.SLDPRT")}, source)
        if d_same["mode"] != "reuse_unchanged":
            raise AssertionError(("source_delta unchanged failed", d_same))
        checks.append("source_delta")

        # Phase 3: 2D drawing_sheet & robotics team fab_pack contracts
        drw_tpl = root / "gb_a3.drwdot"
        drw_tpl.write_bytes(b"fake drwdot")
        drw_sha = hashlib.sha256(drw_tpl.read_bytes()).hexdigest()
        sheet_asm = run("phase3_drawing_sheet_asm", dict(base, id="p3-sheet", steps=[dict(
            op="drawing_sheet", file="A.SLDASM", config="Default",
            template=str(drw_tpl), template_sha256=drw_sha,
            sheet_scale="auto", first_angle=True, font="仿宋",
            views=[
                dict(name="主视", kind="model", view="front", x_mm=120, y_mm=185),
                dict(name="俯视", kind="projected", parent="主视", x_mm=120, y_mm=85),
                dict(name="剖A", kind="section", parent="主视", p1_mm=[0, -40], p2_mm=[0, 40],
                     x_mm=260, y_mm=185, label="A", exclude_parts=["螺钉"]),
            ],
            bom=dict(enabled=True, view="主视", x_mm=410, y_mm=62, top_only=True, auto_balloons=True),
            notes=[dict(text="技术要求\n1. 未注倒角 C0.5。", x_mm=240, y_mm=90)],
            formats=["slddrw", "pdf", "dwg"],
            out_dir=str(root / "drw_out"))]))
        if sheet_asm["cold_reopen"] or sheet_asm["planned_writes"]:
            raise AssertionError(("drawing_sheet should be read-only", sheet_asm))

        reject("phase3_bom_on_part", dict(base, id="p3-bad-bom", steps=[dict(
            op="drawing_sheet", file="A.SLDPRT", config="Default",
            template=str(drw_tpl), bom=dict(enabled=True))]), "bom_require_assembly")

        def sheet(**args):
            return dict(base, steps=[dict(op="drawing_sheet", file="A.SLDASM", template=str(drw_tpl), **args)])

        front = dict(name="Front", kind="model", x_mm=100, y_mm=170)
        child = dict(name="Top", kind="projected", parent="Front", x_mm=100, y_mm=85)
        cut = dict(child, kind="section", p1_mm=[0, 0], p2_mm=[0, 1])
        run("sheet_default_bom", sheet(bom=dict(view="主视")))
        run("sheet_disabled_bom", sheet(views=[front], bom=dict(enabled=False, view="unused")))
        run("sheet_case_insensitive_parent", sheet(views=[front, dict(child, parent="front")]))
        reject("sheet_self", sheet(views=[front, dict(child, parent="TOP")]), "unknown_parent_view")
        reject("sheet_section_self", sheet(views=[front, dict(cut, parent="Top")]), "unknown_parent_view")
        reject("sheet_future_parent", sheet(views=[child, front]), "unknown_parent_view")
        reject("sheet_duplicate_view", sheet(views=[front, dict(child, name="front")]), "duplicate_view")
        reject("sheet_blank_view", sheet(views=[dict(front, name="  ")]), "bad_view_name")
        reject("sheet_zero_line", sheet(views=[front, dict(cut, p2_mm=[0, 0])]), "zero_section_line")
        reject("sheet_blank_exclusion", sheet(views=[front, dict(cut, exclude_parts=[" "])]), "bad_exclusion")
        reject("sheet_unknown_bom", sheet(views=[front], bom=dict(view="主视")), "unknown_bom_view")
        reject("sheet_default_unknown_bom", sheet(bom=dict(view="bogus")), "unknown_bom_view")
        reject("sheet_duplicate_pdf", sheet(formats=["pdf", "PDF"]), "duplicate_format")
        reject("sheet_copy_source", sheet(out_dir=str(source)), "source_output")
        run("sheet_extra_counts", sheet(count_visible_edges=True))
        run("sheet_bom_anchor", sheet(bom=dict(use_anchor=True)))
        run("sheet_bom_position", sheet(bom=dict(use_anchor=False, x_mm=320, y_mm=65)))
        reject("sheet_bom_anchor_bad", sheet(bom=dict(use_anchor=1)), "invalid_field")
        run("sheet_pdf_in_subdir", sheet(out_dir=str(source / "reports"), formats=["pdf"]))
        reject("sheet_duplicate_export", dict(base, steps=[dict(deliver, formats=["pdf"]), *sheet()["steps"]]),
               "duplicate_export")

        fab = run("phase3_fab_pack", dict(base, id="p3-fab", steps=[dict(
            op="fab_pack", file="A.SLDASM", config="Default",
            out_dir=str(root / "fab_out"),
            drawing_template=str(drw_tpl), drawing_template_sha256=drw_sha,
            generate_drawings=True, strip_dxf_watermark=True, bom_csv=True, max_parts=50)]))
        if fab["cold_reopen"] or fab["planned_writes"]:
            raise AssertionError(("fab_pack should be read-only", fab))

        reject("phase3_fab_on_part", dict(base, id="p3-bad-fab", steps=[dict(
            op="fab_pack", file="A.SLDPRT", config="Default")]), "fab_require_assembly")
        pack = dict(op="fab_pack", file="A.SLDASM")
        reject("fab_copy_source", dict(base, steps=[dict(pack, out_dir=str(source))]), "source_output")
        reject("fab_blank_exclude", dict(base, steps=[dict(pack, exclude_patterns=[""])]), "bad_exclusion")
        reject("fab_blank_include", dict(base, steps=[dict(pack, include_patterns=[" "])]), "bad_exclusion")
        reject("fab_duplicate", dict(base, steps=[pack, pack]), "duplicate_export")

        # Bonus features: loft, pipe_sweep, face_edges chamfer/fillet
        run("phase2_loft_sweep_face_edges", dict(base, id="p2-bonus", steps=[
            dict(op="build_part", file="LoftPipe.SLDPRT", config="默认",
                 origin="bonus_offline", template=str(tpl), template_sha256=tpl_sha,
                 database="solidworks materials", material="6061 合金",
                 expect=dict(sketches=3),
                 features=[
                     dict(title="变截面放样", kind="loft", axis="z",
                          sections=[
                              dict(pos=0, polygons=[[[-15, -15], [15, -15], [15, 15], [-15, 15]]]),
                              dict(pos=30, circles=[[0, 0, 20]]),
                          ]),
                     dict(title="顶面全边倒角", kind="chamfer", distance=1.0,
                          face_edges=[dict(normal=[0, 0, 1], witness=[0, 0, 30])]),
                     dict(title="空心管路径", kind="pipe_sweep", axis="y", pos=0,
                          diameter=8, wall_thickness=1.5,
                          path=dict(start=[0, 0], segments=[
                              dict(type="line", to=[25, 0]),
                              dict(type="arc", to=[35, 10], center=[25, 10], ccw=True),
                              dict(type="line", to=[35, 30]),
                          ])),
                 ]),
        ]))

        # v1.2 contracts: overlapping_circles rejection, concentric circles allowed,
        # drawing_sheet explicit sheet_scale & display_mode validation
        reject("v12_overlapping_circles", dict(base, id="v12-overlap", steps=[
            dict(op="build_part", file="BadOverlap.SLDPRT", config="默认",
                 origin="v12_offline", template=str(tpl), template_sha256=tpl_sha,
                 database="solidworks materials", material="6061 合金",
                 expect=dict(sketches=1),
                 features=[
                     dict(title="葫芦孔重叠双圆", kind="boss", axis="z", lo=0, hi=10,
                          circles=[[0, 0, 12], [8, 0, 12]]),
                 ]),
        ]), "overlapping_circles")

        run("v12_concentric_circles_ok", dict(base, id="v12-concentric", steps=[
            dict(op="build_part", file="RingOk.SLDPRT", config="默认",
                 origin="v12_offline", template=str(tpl), template_sha256=tpl_sha,
                 database="solidworks materials", material="6061 合金",
                 expect=dict(sketches=1),
                 features=[
                     dict(title="同心圆环", kind="boss", axis="z", lo=0, hi=2,
                          circles=[[0, 0, 13.4], [0, 0, 10.2]]),
                 ]),
        ]))

        run("v12_drawing_sheet_scale_and_display_mode", dict(base, id="v12-sheet-scale", steps=[dict(
            op="drawing_sheet", file="A.SLDASM", config="Default",
            template=str(drw_tpl), template_sha256=drw_sha,
            sheet_scale=[1, 1], first_angle=True, font="仿宋",
            views=[
                dict(name="主视", kind="model", view="front", x_mm=230, y_mm=395, display_mode="hlr"),
                dict(name="俯视", kind="projected", parent="主视", x_mm=230, y_mm=195, display_mode="hlv"),
                dict(name="轴测", kind="model", view="iso", x_mm=510, y_mm=195, scale=[0.75, 1], display_mode="shaded_edges"),
            ],
            formats=["slddrw", "pdf", "dwg"])]))

        reject("v12_bad_display_mode", dict(base, id="v12-bad-dm", steps=[dict(
            op="drawing_sheet", file="A.SLDASM", config="Default",
            template=str(drw_tpl), sheet_scale=[1, 1],
            views=[dict(name="主视", kind="model", view="front", x_mm=200, y_mm=200, display_mode="invalid_mode")])]),
            "bad_display_mode")

        plain = dict(op="build_part", file="Test.SLDPRT", config="Default", origin="offline",
                     template=str(tpl), template_sha256=tpl_sha, material="Steel", database="db",
                     expect=dict(sketches=1), features=[
                         dict(kind="boss", title="disc", axis="z", lo=0, hi=3, circles=[[0, 0, 20]])])
        trial = {"name": "D1@Sketch1", "from": 20, "to": 21, "unit": "mm"}
        run("new_part_trial", dict(base, steps=[dict(plain, trials=[trial])]))
        for label, bad, code in (
            ("bad_unit", dict(trial, unit="bananas"), "bad_unit"),
            ("unchanged", dict(trial, to=20), "no_change"),
            ("bad_delta", dict(trial, expect=dict(volume=3)), "unknown_field"),
        ):
            reject("new_part_" + label, dict(base, steps=[dict(plain, trials=[bad])]), code)
        reject("new_part_bad_expect", dict(base, steps=[
            dict(plain, expect=dict(sketches=1, bodies=-1))]), "bad_count")

        trace = dict(op="trace", file="A.SLDASM", config="Default", all_loaded=True, mates=True)
        digest = __import__("hashlib").sha256(base_trace_file.read_bytes()).hexdigest()
        pinned = dict(trace, base_trace=str(base_trace_file), base_trace_sha256=digest)
        run("pinned_trace", dict(base, steps=[pinned]))
        reject("digest_without_trace", dict(base, steps=[dict(trace, base_trace_sha256=digest)]), "bad_base_trace")
        base_trace_file.write_text("changed", encoding="utf-8")
        reject("trace_changed", dict(base, steps=[pinned]), "bad_base_trace")

        for label in ("one", "two"):
            (source / label).mkdir()
            (source / label / "asm.SLDASM").write_bytes(b"offline")
        batch = dict(op="dependencies", files=["one/asm.SLDASM", r"two\asm.SLDASM"], preflight=True)
        plan = run("preflight_nested", dict(base, steps=[batch]))
        assert plan["planned_writes"] == [] and not plan["cold_reopen"]
        view = run("preflight_stored_configs", dict(base, steps=[dict(batch, stored_configs=True)]))
        assert view["planned_writes"] == [] and not view["cold_reopen"]
        reject("preflight_view_only", dict(base, steps=[dict(batch, preflight=False, stored_configs=True)]), "bad_scope")
        reject("preflight_view_bool", dict(base, steps=[dict(batch, stored_configs=1)]), "invalid_field")
        reject("preflight_repeat", dict(base, steps=[dict(batch, repeat=2)]), "bad_scope")
        reject("preflight_duplicate", dict(base, steps=[
            dict(batch, files=["one/asm.SLDASM", r"ONE\asm.sldasm"])]), "duplicate_target")
        reject("preflight_escape", dict(base, steps=[dict(batch, files=["../asm.SLDASM"])]), "unsafe_name")
        reject("preflight_part", dict(base, steps=[dict(batch, files=["A.SLDPRT"])]), "missing_file")

    print(json.dumps({"passed": len(checks), "checks": checks}, ensure_ascii=False))


if __name__ == "__main__":
    main()
