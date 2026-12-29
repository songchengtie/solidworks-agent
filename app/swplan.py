"""Optional Python input builder. COM always runs behind the same swjob.exe as the JSON CLI."""
from __future__ import annotations
import json
import re
from pathlib import Path
import subprocess
from typing import Any

EXE = Path(__file__).resolve().parent / 'bin/swjob.exe'


def _request(*args, exe: Path) -> dict[str, Any]:
    child = subprocess.run([str(exe), *map(str, args), '--json'], stdout=subprocess.PIPE, check=False)
    result = json.loads(child.stdout.decode('utf-8-sig'))
    result['exit_code'] = child.returncode
    return result


def command(verb: str, arg: str | Path | None = None, *, exe: Path = EXE) -> dict[str, Any]:
    """Wait for the CLI and return its JSON. The caller must check state and exit_code."""
    return _request(verb, *(() if arg is None else (arg,)), exe=exe)


def query(job_id: str, topic: str = 'steps', *, match: str = '', step: int | None = None,
          file: str = '', config: str = '', feature: str = '', dimension: str = '',
          offset: int = 0, limit: int = 12, rehash: bool = False, current: bool = False,
          exe: Path = EXE) -> dict[str, Any]:
    """Search a completed job without opening SW. An empty covered_steps means no such measurement."""
    args = ['query', job_id, topic, '--offset', str(offset), '--limit', str(limit)]
    for key, value in [('match', match), ('file', file), ('feature', feature), ('config', config),
                       ('dimension', dimension)]:
        if value:
            args.extend(('--' + key, value))
    if step is not None:
        args.extend(('--step', str(step)))
    if rehash:
        args.append('--rehash')
    if current:
        args.append('--current')
    return _request(*args, exe=exe)


def pick(job_id: str, *, diameter: float, length: float, grip: float | None, config: str,
         revision: str, head: str = 'socket_cap', file: str = '', exe: Path = EXE) -> dict[str, Any]:
    """Find one measured part. Pass result['reuse'] on the matching assembly insert."""
    args = ['pick', job_id, '--head', head, '--diameter', diameter, '--length', length, '--grip',
            'none' if grip is None else grip, '--config', config, '--revision', revision]
    if file:
        args.extend(('--file', file))
    return _request(*args, exe=exe)


def target(file: str, *, config: str = '', features=(), impact: bool = False) -> dict:
    out = dict(file=file, config=config, impact=impact)
    if features:
        out['features'] = [features] if isinstance(features, str) else list(features)
    return out


def change(dimension: str, old: float, new: float, unit: str = 'mm', **checks) -> dict:
    """Use checks only for a reversible trial. A permanent edit accepts an after-shape on its part step."""
    result = {'name': dimension, 'from': old, 'to': new, 'unit': unit}
    if checks:
        result['expect'] = checks
    return result


def pose(rotation, translation_mm) -> list:
    """Map a point from local to assembly coordinates using the SW row-vector convention."""
    rows = [list(row) for row in rotation]
    move = list(translation_mm)
    if len(rows) != 3 or any(len(row) != 3 for row in rows) or len(move) != 3:
        raise ValueError('expected a 3 by 3 rotation and three offsets')
    return [v for row in rows for v in row] + move


def check_id(job_id: str):
    if (not re.fullmatch(r'[a-zA-Z0-9_-]{1,64}', job_id) or
            re.fullmatch(r'con|nul|aux|prn|com[0-9]|lpt[0-9]', job_id, re.I)):
        raise ValueError('任务 ID 限 1 至 64 个字母、数字、-、_，不能是 Windows 设备名')
    return job_id


class Job:
    def __init__(self, job_id: str, source: str | Path, *, engine: str | None = None, notes: str = ''):
        check_id(job_id)
        self.data = dict(schema=1, id=job_id, source=str(Path(source).resolve(strict=True)), units='mm-deg', steps=[])
        if engine:
            self.data['engine'] = engine
        if notes:
            self.data['notes'] = notes

    def step(self, op: str, **parameters) -> Job:
        self.data['steps'].append(dict(op=op, **parameters))
        return self

    def inspect(self, file: str, *, config: str = '', deep: bool = False, **counts) -> Job:
        return self.step('inspect', file=file, config=config, strict=True, deep=deep, expect=counts)

    def trace(self, file: str, *, config: str = '', targets=(), all_loaded: bool = False,
              diagnostic: bool = False, mates: bool = False, display: bool = False,
              rebuild: str = '', base_trace: str | Path = '', base_trace_sha256: str = '') -> Job:
        """Read selected features and optionally their assembly context. No document save."""
        args: dict[str, Any] = dict(file=file, config=config, all_loaded=all_loaded, diagnostic=diagnostic,
                    mates=mates, display=display)
        if targets:
            args['targets'] = list(targets)
        if rebuild:
            args['rebuild'] = rebuild
        if base_trace:
            args['base_trace'] = str(Path(base_trace).resolve())
        if base_trace_sha256:
            args['base_trace_sha256'] = base_trace_sha256
        return self.step('trace', **args)

    def probe(self, file: str, config: str, *, target: str, target_config: str, cases, fit: dict) -> Job:
        return self.step('probe', file=file, config=config, target=target, target_config=target_config,
                         cases=list(cases), fit=fit)

    def turn(self, file: str, config: str, *, cases, method='drag') -> Job:
        return self.step('turn', file=file, config=config, cases=list(cases), method=method)

    def stock(self, items) -> Job:
        return self.step('stock', items=list(items))

    def pattern(self, file: str, config: str, *, action: str = 'read', **recipe) -> Job:
        """Use a pinned pattern recipe. Only explicit replay may save the assembly copy."""
        return self.step('pattern', file=file, config=config, action=action, **recipe)

    def part(self, file: str, config: str, *, trials=(), edits=(), expect=None, after=None,
             database: str = '', material: str = '') -> Job:
        values = dict(file=file, config=config, trials=list(trials), set=list(edits))
        if database or material:
            values['database'] = database
            values['material'] = material
        if expect is not None:
            values['expect'] = expect
        if after is not None:
            values['after'] = after
        return self.step('part', **values)

    def export(self, file: str, *, config: str = '', formats=(), views=(), parts=(),
               out_dir: str | Path = '', rebuild: str = '',
               strip_dxf_watermark: bool | None = None) -> Job:
        values: dict[str, Any] = dict(file=file, config=config)
        if formats:
            values['formats'] = list(formats)
        if views:
            values['views'] = list(views)
        if parts:
            values['parts'] = list(parts)
        if out_dir:
            values['out_dir'] = str(Path(out_dir).resolve())
        if rebuild:
            values['rebuild'] = rebuild
        if strip_dxf_watermark is not None:
            values['strip_dxf_watermark'] = strip_dxf_watermark
        return self.step('export', **values)

    def props(self, file: str, *, config: str = '', prop_config: str = '',
              edits=(), delete=()) -> Job:
        values: dict[str, Any] = dict(file=file, config=config, prop_config=prop_config)
        if edits:
            values['set'] = list(edits)
        if delete:
            values['delete'] = list(delete)
        return self.step('props', **values)

    def drawing_sheet(self, file: str, template: str | Path, *, config: str = '',
                      sheet_scale='auto', first_angle: bool = True, font: str = '仿宋',
                      views=(), auto_dimensions: bool | None = None, dimensions=None, bom: dict | None = None,
                      notes=(), formats=('slddrw', 'pdf'), out_dir: str | Path = '',
                      rebuild: str = 'auto', strip_dxf_watermark: bool = True) -> Job:
        values: dict[str, Any] = dict(
            file=file, config=config, template=str(Path(template).resolve()),
            sheet_scale=sheet_scale, first_angle=first_angle, font=font,
            formats=list(formats), rebuild=rebuild, strip_dxf_watermark=strip_dxf_watermark,
        )
        if views:
            values['views'] = list(views)
        if auto_dimensions is not None:
            values['auto_dimensions'] = auto_dimensions
        if dimensions is not None:
            values['dimensions'] = list(dimensions)
        if bom is not None:
            values['bom'] = dict(bom)
        if notes:
            values['notes'] = list(notes)
        if out_dir:
            values['out_dir'] = str(Path(out_dir).resolve())
        return self.step('drawing_sheet', **values)

    def fab_pack(self, file: str, *, config: str = '', out_dir: str | Path = '',
                 drawing_template: str | Path = '', generate_drawings: bool = False,
                 strip_dxf_watermark: bool = True, bom_csv: bool = True,
                 rebuild: str = 'auto', include_patterns=(), exclude_patterns=(),
                 max_parts: int | None = None, font: str = '仿宋') -> Job:
        values: dict[str, Any] = dict(
            file=file, config=config, generate_drawings=generate_drawings,
            strip_dxf_watermark=strip_dxf_watermark, bom_csv=bom_csv,
            rebuild=rebuild, font=font,
        )
        if out_dir:
            values['out_dir'] = str(Path(out_dir).resolve())
        if drawing_template:
            values['drawing_template'] = str(Path(drawing_template).resolve())
        if include_patterns:
            values['include_patterns'] = list(include_patterns)
        if exclude_patterns:
            values['exclude_patterns'] = list(exclude_patterns)
        if max_parts is not None:
            values['max_parts'] = max_parts
        return self.step('fab_pack', **values)

    def assembly(self, file: str, config: str, *, before: tuple[int, int], after: tuple[int, int], **actions) -> Job:
        def counts(v):
            n, m = v
            return dict(components=n, mates=m)
        return self.step('assembly', file=file, config=config, before=counts(before), after=counts(after), **actions)

    @staticmethod
    def edge_circle(key: str, center, axis, radius: float, witness) -> dict:
        """Describe a circular native edge for a gear mate in assembly coordinates (mm)."""
        return dict(key=key, entity='edge', center=list(center), axis=list(axis),
                    radius=radius, witness=list(witness))

    @staticmethod
    def sketch_circle(key: str, feature: str, segment_id, radius: float) -> dict:
        """Describe a circular sketch segment, matching SolidWorks EXTSKETCHSEGS gear references."""
        return dict(key=key, entity='sketch_segment', feature=feature,
                    segment_id=list(segment_id), radius=radius)

    @staticmethod
    def edge_line(key: str, origin, direction, witness) -> dict:
        """Describe a straight native edge for the rack side of a rack-pinion mate."""
        return dict(key=key, entity='edge', line_origin=list(origin),
                    line_direction=list(direction), witness=list(witness))

    @staticmethod
    def face_cylinder(key: str, center, axis, radius: float, witness, *,
                      inner: bool = False) -> dict:
        """Describe a cylindrical native face for a rack-pinion mate."""
        return dict(key=key, center=list(center), axis=list(axis), radius=radius,
                    inner=inner, witness=list(witness))

    @staticmethod
    def face_plane(key: str, normal, witness) -> dict:
        """Describe a planar native face in assembly coordinates (mm)."""
        return dict(key=key, normal=list(normal), witness=list(witness))

    @staticmethod
    def parallel_mate(name: str, first: dict, second: dict, *, role: str = '', reason: str = '') -> dict:
        return dict(name=name, kind='parallel', a=first, b=second, lock=False, role=role, reason=reason)

    @staticmethod
    def perpendicular_mate(name: str, first: dict, second: dict, *, role: str = '', reason: str = '') -> dict:
        return dict(name=name, kind='perpendicular', a=first, b=second, lock=False, role=role, reason=reason)

    @staticmethod
    def angle_mate(name: str, first: dict, second: dict, angle_deg: float, *,
                   role: str = '', reason: str = '') -> dict:
        return dict(name=name, kind='angle', a=first, b=second, lock=False,
                    angle_deg=angle_deg, role=role, reason=reason)

    @staticmethod
    def tangent_mate(name: str, first: dict, second: dict, *, role: str = '', reason: str = '') -> dict:
        return dict(name=name, kind='tangent', a=first, b=second, lock=False, role=role, reason=reason)

    @staticmethod
    def width_mate(name: str, width_a: dict, width_b: dict, tab_a: dict, tab_b: dict, *,
                   constraint_type: str = 'centered', distance: float | None = None,
                   percent: float | None = None, flip: bool = False,
                   role: str = '', reason: str = '') -> dict:
        d = dict(name=name, kind='width', width_a=width_a, width_b=width_b,
                 tab_a=tab_a, tab_b=tab_b, constraint_type=constraint_type,
                 flip=flip, lock=False, role=role, reason=reason)
        if distance is not None:
            d['distance'] = distance
        if percent is not None:
            d['percent'] = percent
        return d

    @staticmethod
    def symmetric_mate(name: str, first: dict, second: dict, plane: dict | str, *,
                       role: str = '', reason: str = '') -> dict:
        pl = {'assembly_plane': plane} if isinstance(plane, str) else plane
        return dict(name=name, kind='symmetric', a=first, b=second, plane=pl,
                    lock=False, role=role, reason=reason)

    @staticmethod
    def limit_distance_mate(name: str, first: dict, second: dict, min_distance: float, max_distance: float, *,
                            distance: float | None = None, role: str = '', reason: str = '') -> dict:
        d = dict(name=name, kind='limit_distance', a=first, b=second,
                 min_distance=min_distance, max_distance=max_distance,
                 lock=False, role=role, reason=reason)
        if distance is not None:
            d['distance'] = distance
        return d

    @staticmethod
    def limit_angle_mate(name: str, first: dict, second: dict, min_angle_deg: float, max_angle_deg: float, *,
                         angle_deg: float | None = None, role: str = '', reason: str = '') -> dict:
        d = dict(name=name, kind='limit_angle', a=first, b=second,
                 min_angle_deg=min_angle_deg, max_angle_deg=max_angle_deg,
                 lock=False, role=role, reason=reason)
        if angle_deg is not None:
            d['angle_deg'] = angle_deg
        return d

    @staticmethod
    def gear_mate(name: str, first: dict, second: dict, numerator: float, denominator: float,
                  *, reverse: bool = False, role: str = '', reason: str = '') -> dict:
        return dict(name=name, kind='gear', a=first, b=second, lock=False,
                    ratio_numerator=numerator, ratio_denominator=denominator,
                    reverse=reverse, role=role, reason=reason)

    @staticmethod
    def rack_pinion_mate(name: str, rack_edge: dict, pinion_face: dict, diameter: float,
                         *, reverse: bool = False, role: str = '', reason: str = '') -> dict:
        return dict(name=name, kind='rack_pinion', a=rack_edge, b=pinion_face, lock=False,
                    diameter=diameter, reverse=reverse, role=role, reason=reason)

    def replace_component(self, name: str, file: str, config: str, *, pose_value=None,
                          installation: str = 'moving', module: str = '', role: str = '') -> Job:
        item = dict(name=name, file=file, config=config, installation=installation,
                    module=module, role=role)
        if pose_value is not None:
            item['pose'] = list(pose_value)
        if not self.data['steps'] or self.data['steps'][-1].get('op') != 'assembly':
            raise ValueError('replace_component must follow an assembly step')
        self.data['steps'][-1].setdefault('replace', []).append(item)
        return self

    def write(self, path: str | Path) -> Path:
        path = Path(path).resolve()
        path.parent.mkdir(parents=True, exist_ok=True)
        text = json.dumps(self.data, ensure_ascii=False, indent=2, allow_nan=False) + '\n'
        if path.exists():
            if path.read_text(encoding='utf-8') != text:
                raise FileExistsError(f'清单已存在且不同，请换版本和任务号。{path}')
        else:
            with path.open('x', encoding='utf-8', newline='\n') as f:
                f.write(text)
        return path

    def submit(self, path: str | Path, *, execute: bool = False, exe: Path = EXE) -> dict[str, Any]:
        """By default only validate the manifest. Set execute=True to submit live work."""
        manifest = self.write(path)
        return command('run' if execute else 'plan', manifest, exe=exe)
