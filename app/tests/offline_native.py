"""Offline v0.3 validations using invented text records, never a CAD session."""
from __future__ import annotations
import argparse
from copy import deepcopy
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from swplan import EXE, Job, change, target, query, pick


def write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(data, ensure_ascii=False, allow_nan=False), encoding='utf-8')
    return hashlib.sha256(path.read_bytes()).hexdigest()


def exercise(tmp: Path, exe: Path):
    checks = []
    home = tmp / 'jobs-test'
    example = tmp / '原生'
    example.mkdir()
    for name in ('装配.SLDASM', '垫.SLDPRT', '螺钉.SLDPRT'):
        (example / name).write_bytes(name.encode())
    hashes = {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in example.iterdir()}
    a, p, b, cfg, dim = '装配.SLDASM', '垫.SLDPRT', '螺钉.SLDPRT', '默认', 'D1@草图2'
    os.environ.update(SWJOB_HOME=str(home), SWLIB_LOCK_FILE=str(tmp / 'lock'), SWJOB_OFFLINE_ONLY='1')

    def check(name, cond, detail=None):
        if not cond:
            raise AssertionError((name, detail))
        checks.append(name)

    for ident in ('../bad', 'CON', 'Lpt0', '', 'x'*65):
        try:
            Job(ident, example)
        except ValueError:
            check('reject id ' + repr(ident), True)
        else:
            raise AssertionError(ident)

    def invoke(*args, code=0):
        result = subprocess.run([exe, *map(str, args)], capture_output=True, timeout=30)
        data = json.loads(result.stdout.decode('utf-8-sig'))
        if result.returncode != code:
            raise AssertionError((args, data, result.stderr[-400:]))
        return data

    def plan(name, steps, code=None, writes=()):
        request = dict(schema=1, units='mm-deg', id='fixture', engine='direct', source=str(example), steps=steps)
        path = tmp / 'manifest.json'
        write(path, request)
        result = invoke('plan', path, code=2 if code else 0)
        if code:
            check(name, result['error']['code'] == code, result)
        else:
            check(name, result['planned_writes'] == list(writes) and result['cold_reopen'] == bool(writes), result)

    base = Job('native', example, engine='direct').trace(a, targets=[
        target(p, features='草图2', impact=True, config=cfg)]).data['steps'][0]
    plan('targeted trace', [base])
    plan('whole and selected conflict', [dict(base, all_loaded=True)], 'bad_scope')
    plan('missing target', [dict(base, targets=[target('未知.SLDPRT')])], 'missing_file')
    plan('duplicate target', [dict(base, targets=[target(p), target(p)])], 'duplicate_target')
    plan('duplicate feature', [dict(base, targets=[target(p, features=['A', 'a'])])], 'bad_features')
    plan('no impact on part root', [dict(base, file=p)], 'bad_scope')
    plan('no assembly mates on part', [dict(op='trace', file=p, mates=True)], 'bad_scope')
    plan('display bool', [dict(base, display=1)], 'invalid_field')
    plan('display only on root', [dict(base, display=True)], 'bad_scope')
    plan('display not on all loaded', [dict(op='trace', file=a, all_loaded=True, display=True)], 'bad_scope')
    plan('root display', [dict(op='trace', file=a, targets=[target(a)], display=True)])
    plan('trace cannot save', [dict(base, save=True)], 'unknown_field')
    cmd = ['trace', 'cli01', example / p, '--direct', '--plan']
    info = invoke(*cmd, '--within', a, '--config', cfg, '--trial', dim, 5, 5.2, 'mm',
                  '--feature', '草图2', '--feature', '切除')
    check('trace CLI plan', info['steps'] == ['part', 'trace'] and info['planned_writes'] == [], info)
    check('trace does not start on plan', not (home / 'jobs').exists())
    for name, args, code in (
        ('scope escape', ['--within', tmp / a], 'bad_scope'),
        ('trial requires configuration', ['--trial', dim, 5, 5.2, 'mm'], 'usage'),
        ('no invalid number', ['--trial', dim, 5, 'NaN', 'mm', '--config', cfg], 'invalid_number'),
        ('duplicate option', ['--config', cfg, '--config', cfg], 'usage'),
        ('root option ignored', ['--root-config', cfg], 'usage'),
        ('display within', ['--within', a, '--display'], 'usage'),
        ('invalid unit', ['--trial', dim, 5, 6, 'inch', '--config', cfg], 'usage'),
    ):
        check(name, invoke(*cmd, *args, code=2)['error']['code'] == code)

    fit = dict(carrier=p, shaft=b, bore_mm=3.2, shaft_mm=3, expected=6, seat_radius_mm=2)
    trial = change(dim, 5, 5.2)
    probe = Job('probe', example).probe(a, cfg, target=p, target_config=cfg, fit=fit,
                                       cases=[dict(name='x', set=[trial])]).data['steps'][0]
    plan('probe is read only', [probe])
    plan('probe empty', [dict(probe, cases=[])], 'bad_cases')
    plan('probe duplicate edit', [dict(probe, cases=[dict(name='x', set=[trial, trial])])], 'duplicate_dimension')
    plan('witness inside bore', [dict(probe, fit=dict(fit, seat_radius_mm=1))], 'bad_fit')
    turn = Job('turn', example).turn(a, cfg, cases=[dict(name='试转', component='轴', axis_mate='同心',
                                     angle_deg=2)]).data['steps'][0]
    plan('turn is read only', [turn])
    plan('turn method', [dict(turn, method='unfix')], 'turn_method')
    plan('turn ambiguous angle', [dict(turn, cases=[dict(turn['cases'][0], angle_deg=180)])], 'bad_turn')
    pattern = Job('rep', example).pattern(a, cfg, sha256=hashes[a], origin='test', seed='轴-1', linear='线性',
             mirror='镜向', count=3, spacing_mm=10, trial_mm=10.1, carrier_sha256=hashes[p],
             shaft_sha256=hashes[b], fit=fit).data['steps'][0]
    plan('pattern default read only', [pattern])
    plan('pattern trial read only', [dict(pattern, action='trial')])
    plan('pattern replay reopens', [dict(pattern, action='replay')], writes=[a])
    plan('pattern stale assembly', [dict(pattern, sha256='x')], 'pattern_source')
    plan('pattern stale plate', [dict(pattern, carrier_sha256='x')], 'pattern_carrier')
    plan('pattern stale seed', [dict(pattern, shaft_sha256='x')], 'pattern_shaft')
    plan('pattern requires complete coverage', [dict(pattern, count=4)], 'pattern_recipe')
    plan('pattern isolated', [base, pattern], 'pattern_source')
    entry = dict(file=b, config=cfg, origin='BR', revision='01', sha256=hashes[b], head='socket_cap',
                 diameter_mm=3, length_mm=30, nut=True, grip_mm=26, head_diameter_mm=5.5, head_height_mm=3,
                 key_mm=2.5, nut_af_mm=5.5, nut_height_mm=2.4)
    stock = Job('catalog', example).stock([entry]).data['steps'][0]
    plan('catalog read only', [stock])
    plan('stale stock', [dict(stock, items=[dict(entry, sha256='0')])], 'stock_hash')
    plan('stock too long nut', [dict(stock, items=[dict(entry, grip_mm=29)])], 'stock_grip')
    plan('no grip for single', [dict(stock, items=[dict(entry, nut=False)])], 'stock_grip')
    plan('no head substitution', [dict(stock, items=[dict(entry, head='button')])], 'stock_head')
    plan('catalog duplicate', [dict(stock, items=[entry, entry])], 'duplicate_stock')
    ins = dict(key='一', file=p, config=cfg, pose=[1,0,0,0,1,0,0,0,1,0,0,0], reuse=entry)
    build = Job('assembly', example).assembly(a, cfg, before=(1, 0), after=(2, 0), insert=[ins]).data['steps'][0]
    plan('insert different part rejected', [build], 'stock_identity')

    # Artificial verified records. Inconsistent revisions, skipped trials and repeated
    # coaxial cylinders must never look like evidence for a dimension-to-hole mapping.
    job = 'sealed'
    folder = home / 'jobs' / job
    attempt = folder / 'attempt-001'
    work = attempt / 'work'
    work.mkdir(parents=True)
    for f in example.iterdir():
        (work / f.name).write_bytes(f.read_bytes())
    cyl = [2, -5, 5, 3.2]
    run = dict(trial=trial, restored=True, delta=dict(removed=[cyl], added=[[2, -5.2, 5, 3.2]],
               box_delta=[0]*6, volume_delta=0, unrelated_dimensions=18))
    part = dict(file=p, source_sha256=hashes[p], initial=dict(config=cfg, cylinders=[cyl]),
                final=dict(config=cfg, dims={dim:[2, 5]}, units={dim:'mm'}), commit=False, runs=[run])
    bore = dict(kind='bore', name='垫-1', feature='切除', parent_sketches=['草图2'], file=p,
                config=cfg, local_center_mm=[-5,5,1.5], local_axis=[0,0,1], diameter_mm=3.2)
    rec = dict(file=p, config=cfg, owner=None, sha256=hashes[p], features=[], issues=[],
               dimensions=[dict(name=dim, owner=dict(name='草图2'), driving=True, value=5, unit='mm')],
               sketches=[dict(name='草图2', status=2, fixed=1)])
    trace = dict(file=a, config=cfg, diagnostic=True, rebuilt=True, scopes=dict(impact=True, full_mates=False),
                 totals={}, records=[rec], context=dict(impact=[bore], mates=[], issues=[]))
    steps = [dict(op='part', step=1, file=p, result=dict(trials=1, saved=False)),
             dict(op='trace', step=2, file=a, result=dict(file=a, scopes=trace['scopes'])),
             dict(op='stock', step=3, file=None, result=dict(stock=1))]
    records = {'steps.json':steps, 'part-1.json':part, 'trace-2.json':trace, 'input.json':hashes,
               'output.json':hashes, 'request.json':dict(source=str(example)),
               'stock-3.json':dict(items=[dict(entry=entry, config=cfg)])}

    def seal(data):
        digests = {name:write(attempt / name, obj) for name, obj in data.items()}
        write(folder / 'state.json', dict(state='succeeded', id=job, number=1, work=str(work), attempt=str(attempt),
              record_hashes=digests, plan=str(tmp / 'manifest.json')))

    def impacts():
        return query(job, 'impact', file=p, dimension=dim, config=cfg, feature='草图2', step=2, exe=exe)
    seal(records)
    result = impacts()
    check('measured link', result['total'] == 1 and
          result['rows'][0]['data']['controls'][0]['change_mm'] == -0.2, result)
    for name, edit in (
            ('different digest', lambda d: d['part-1.json'].update(source_sha256='bad')),
            ('different config', lambda d: d['part-1.json']['initial'].update(config='其他')),
            ('unknown driving', lambda d: d['trace-2.json']['records'][0]['dimensions'][0].update(driving=None)),
            ('different diameter', lambda d: d['trace-2.json']['context']['impact'][0].update(diameter_mm=3.3)),
            ('failed rebuild', lambda d: d['trace-2.json'].update(rebuilt=False)),
            ('committed part', lambda d: d['part-1.json'].update(commit=True)),
            ('unrestored trial', lambda d: d['part-1.json']['runs'][0].update(restored=False)),
            ('ambiguous same axis', lambda d: d['part-1.json']['initial']['cylinders'].append(cyl)),
            ('unrecorded changes', lambda d: d['part-1.json']['runs'][0]['delta'].update(added=[]))):
        data = deepcopy(records)
        edit(data)
        seal(data)
        result = impacts()
        check(name, result.get('coverage') == 'not_recorded' and result['total'] == 0, result)
    seal(records)
    check('exact owner', query(job, 'dimensions', feature='草图2', step=2, exe=exe)['total'] == 1)
    check('unknown owner', query(job, 'dimensions', feature='切除', step=2, exe=exe)['total'] == 0)
    check('no false cold evidence', query(job, 'reopen', exe=exe)['coverage'] == 'not_recorded')
    check('findings', query(job, 'findings', exe=exe)['rows'][0]['data']['status'] == 2)
    check('stock config', query(job, 'stock', config=cfg, exe=exe)['total'] == 1)
    check('wrong stock config', query(job, 'stock', config='其他', exe=exe)['total'] == 0)
    cold = deepcopy(records)
    cold['verify/steps.json'] = [dict(step=1, total_ms=91, result=dict(config=cfg))]
    cold['verify/checked-1.json'] = dict(actual=dict(config=cfg))
    seal(cold)
    state = json.loads((folder / 'state.json').read_text(encoding='utf-8'))
    write(folder / 'state.json', dict(state, verification='verified'))
    check('reopen report', query(job, 'reopen', config=cfg, exe=exe)['rows'][0]['data']['elapsed_ms'] == 91)
    (attempt / 'verify/checked-1.json').write_bytes(b'{}')
    check('reopen proof tamper', query(job, 'reopen', exe=exe)['error']['code'] == 'record_changed')
    seal(records)
    choice = dict(config=cfg, revision='01', diameter=3, length=30, exe=exe)
    check('precise stock', pick(job, grip=26, **choice)['reuse'] == entry)
    check('wrong grip', pick(job, grip=24, **choice)['error']['code'] == 'stock_not_found')
    check('single vs nut', pick(job, grip=None, **choice)['error']['code'] == 'stock_not_found')
    extra = deepcopy(records)
    extra['stock-3.json']['items'].append(dict(entry=dict(entry, file=p), config=cfg))
    seal(extra)
    check('multiple choices', pick(job, grip=26, **choice)['error']['code'] == 'stock_ambiguous')
    seal(records)
    (attempt / 'part-1.json').write_bytes(b'{}')
    check('trial proof tamper', impacts()['error']['code'] == 'record_changed')
    seal(records)
    (example / p).write_bytes(b'edited after test')
    check('input drift', query(job, 'steps', current=True, exe=exe)['error']['code'] == 'source_changed')
    check('stock requires current', pick(job, grip=26, **choice)['error']['code'] == 'source_changed')
    return checks


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--exe', type=Path, default=EXE)
    with tempfile.TemporaryDirectory(prefix='swjob-native-') as folder, patch.dict(os.environ):
        results = exercise(Path(folder), parser.parse_args().exe.resolve(strict=True))
    print(json.dumps(dict(passed=len(results), checks=results), ensure_ascii=False))
