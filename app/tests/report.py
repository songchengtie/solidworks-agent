"""Re-read the BR regression artifacts and bind published metrics to exact CLI/core/adapter bytes."""
from __future__ import annotations
import argparse
from collections import Counter
from datetime import datetime
import hashlib
import json
import os
from pathlib import Path
import statistics
import time
from job_evidence import audit, fingerprint, phase, require, summarize

HOME = Path(os.getenv('SWJOB_HOME') or Path(os.environ['LOCALAPPDATA']) / 'SwJob')


def read(p):
    for attempt in range(7):
        try:
            return json.loads(p.read_text(encoding='utf-8-sig'))
        except PermissionError:
            if attempt == 6:
                raise
            time.sleep(.01 * (attempt + 1))


def digest(p):
    with p.open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()

BIN = Path(__file__).resolve().parents[1] / 'bin'
SUFFIXES = {'.sldprt', '.sldasm', '.slddrw', '.step', '.stp', '.x_t', '.x_b'}
COUNTS = {
    'a1': dict(assemblies=2, moved=612, stationary=66, removed=16, inserted=20, deleted_mates=32,
               created_mates=44, components=682, mates=1476),
    'a2': dict(assemblies=8, inserted=210, created_mates=474),
    'a3': dict(leaves=1825, docs=204, asm=13, parts=191, configs=204, sketches=492, absorbed=491,
               fixed=0, undefined=0, feature_errors=0, mates=3707, mate_errors=0, dependencies=3),
    'p1build': dict(parts=36, generated=35, copied=1, bodies=36, trials=44, dimensions=1072,
                    sketches=108, absorbed=108),
    'p7': dict(parts=5, trials=5, sketches=14, dimensions=235),
    'pad': dict(parts=1, trials=1),
    'deps': {},
}
VERSION_FILES = {'cli': 'swjob.exe', 'core': 'SwJob.Core.dll', 'SwJob.Adapter.dll': 'SwJob.Adapter.dll',
                 'SwJob.swb': 'SwJob.swb'}


def inventory(folder):
    return {f.name: digest(f) for f in folder.iterdir() if f.is_file() and f.suffix.lower() in SUFFIXES
            and not f.name.startswith('~$')}


def state(job):
    require(job.isascii() and job.replace('_', '').replace('-', '').isalnum(), 'bad job')
    s = read(HOME / 'jobs' / job / 'state.json')
    d = HOME / 'jobs' / job / ('attempt-%03d' % s['number'])
    require(s['id'] == job and d.resolve() == Path(s['attempt']).resolve(), 'job path mismatch')
    return s, d


def verify_files(s, d, version):
    require(s['state'] == 'succeeded' and s['mechanical_audit'] == 'not_run', 'incomplete or wrong scope')
    for k, expected in version.items():
        if k in ('core', 'cli') or s['engine'] == 'inproc':
            require(s['runtime'][k].lower() == expected, 'different runtime ' + k)
    req = read(d / 'request.json')
    source = Path(req['source'])
    if not source.is_absolute():
        source = Path(s['plan']).parent / source
    require(inventory(source) == read(d / 'input.json'), 'reference source changed')
    require(inventory(d / 'work') == read(d / 'output.json'), 'workspace inventory changed')
    seals = s['record_hashes']
    require({'request.json', 'steps.json', 'input.json', 'output.json'} <= set(seals), 'unsealed run')
    for name, expected in seals.items():
        require(Path(name).name == name and digest(d / name) == expected, f'record changed {name}')
    ops = req['steps']
    for i, step in enumerate(ops, 1):
        op = step['op']
        if op == 'empty':
            continue
        report = ('references' if op == 'dependencies' else op) + f'-{i}.json'
        require(report in seals, 'report not sealed ' + report)
    return req


def session_info(d, engine, expected_failure=None):
    info = phase(d, engine, expected_failure)
    s = read(d / 'session.json')
    require(s['exit_requested'] and s['frame_policy'] and s['frame_restored']
            and not s['frame_visible_begin'] and not s['frame_visible_end'], 'frame or exit ' + str(d))
    require(s['options_before'] == s['options_after'] and len(s['options_before']) == 3, 'setting mismatch')
    require(not s.get('cleanup_error') and not s.get('preserved'), 'incomplete cleanup')
    events = [json.loads(line) for line in (d / 'events.jsonl').read_text('utf-8-sig').splitlines()]
    starts = [x for x in events if x['stage'] == 'updates.begin']
    ends = [x for x in events if x['stage'] == 'updates.end']
    require(len(starts) == len(ends) and all(not e['detail']['failed'] for e in ends), 'restore flags')
    require(all(e['sw_pid'] == s['sw_pid'] for e in events), 'foreign event')
    profiles = [x for x in events if x['stage'] == 'build_part.restored']
    require(all(not x['detail']['failed'] for x in profiles), 'sketch option restoration')
    info.update(start=s['start'], end=s['end'], born_utc=s['born_utc'], error=expected_failure,
                frame_hidden_at_boundaries=True, prior_processes=len(s['existing']), restored_profiles=len(profiles),
                restored_batches=len(ends), session_sha256=digest(d / 'session.json'))
    return info


def workload_stages(d, case):
    # Adjacent events always use a single process monotonic clock. Never subtract
    # numbers from different SW processes or mix queue time into an operation.
    from collections import defaultdict
    marks = defaultdict(lambda: defaultdict(list))
    for line in (d / 'events.jsonl').read_text('utf-8-sig').splitlines():
        item = json.loads(line)
        if item['step'] > 0:
            marks[item['step']][item['stage']].append(item['elapsed_ms'])
    out = Counter()
    if case == 'a3':
        times = marks[1]
        for label, a, b in [('open', 'open', 'open.return'), ('resolved', 'open.return', 'inspect.rebuild'),
                            ('rebuild', 'inspect.rebuild', 'inspect.rebuild.return'),
                            ('instances', 'inspect.rebuild.return', 'inspect.tree'),
                            ('trees', 'inspect.tree', 'release.references')]:
            out[label] = times[b][0] - times[a][0]
    if case == 'p1build':
        require(len(marks) == 36, 'expected 36 event groups')
        for t in marks.values():
            keys = [('reference', 'build_part.start'), ('generate_or_copy', 'build_part.reference'),
                    ('read_baseline', 'part.baseline'), ('trials', 'part.trial'),
                    ('save', 'save.start'), ('saved', 'save.return')]
            for (label, a), (_, b) in zip(keys, keys[1:]):
                out[label] += t[b][0] - t[a][0]
    require(all(x >= 0 for x in out.values()), 'non-monotonic measurements')
    return dict(out)


def model_details(folder, case, request):
    """Compare individual placements and interfaces, not just aggregate counts."""
    from math import isfinite
    positions, interfaces, records = [], [], []
    for i, step in enumerate(request['steps'], 1):
        op = step['op']
        report = read(folder / f'{op}-{i}.json')
        if op == 'inspect':
            rows = {r['name']: r for r in report['instances']}
            require(len(rows) == len(report['instances']), 'duplicate component path')
            # Feature traversal order is irrelevant here. Preserve sketch ownership.
            for r in sorted(report['records'], key=lambda v: (v['file'], v['config'])):
                records.append([r['file'], r['config'], r['features'], sorted(r['mates']),
                                sorted(r['sketches'], key=fingerprint), sorted(r['dependencies'])])
        else:
            # Both post-solve and cold read have already checked the poses against these targets.
            rows = report['expected']
            for r in sorted(report['interfaces'], key=lambda v: v['mate']):
                interfaces.append([i, r['mate'], r['kind'], r['first'], r['second'],
                                   r['nominal_distance_mm'], r.get('nominal_radial_clearance_mm')])
        for name, r in sorted(rows.items()):
            values = r['pose']
            require(len(values) == 12 and all(isfinite(v) for v in values), 'invalid transform ' + name)
            pose = [float(v) if v != 0 else 0.0 for v in values]
            positions.append([i, name, r['file'], r['config'], r['fixed_position'], pose])
    expected = {'a1': (682, 44, 0), 'a2': (728, 474, 0), 'a3': (1840, 0, 204)}
    sizes = len(positions), len(interfaces), len(records)
    require(sizes == expected[case], f'{case} placement or interface coverage {sizes}')
    return {key: {'count': len(data), 'sha256': fingerprint(data)}
            for key, data in [('components', positions), ('interfaces', interfaces), ('document_records', records)]
            if data}


def compare_models(runs):
    if not runs:
        return
    first = runs[0]
    for r in runs[1:]:
        for key in ('model_details', 'trial_digest'):
            require(r.get(key) == first.get(key), f"{key} differs: {r['job']} vs {first['job']}")


def extended(job, case, version):
    require(case in COUNTS, 'unexpected BR case ' + case)
    s, d = state(job)
    req = verify_files(s, d, version)
    row = audit(job, rehash=False)
    for key, val in COUNTS[case].items():
        require(row['counts'][key] == val, f'{job}.{key} != {val}')
    roots = ([d / ('segment-%03d' % (n+1)) for n in range(len(s['model_sessions']))]
             if s.get('model_sessions') else [d])
    if s.get('saved'):
        roots.append(d / 'verify')
    sessions = [session_info(p, s['engine']) for p in roots]
    require(len(sessions) == {'a1': 3, 'a2': 2, 'pad': 2, 'p1build': 2}.get(case, 1), 'session count')
    require(row['changed'] == {'a1': 2, 'a2': 8, 'pad': 1, 'p1build': 36}.get(case, 0), 'changed files')
    row['excluding_queue_ms'] = row['elapsed_ms'] - row['queue_ms']
    row['all_startup_ms'] = sum(q['startup_ms'] for q in sessions)
    row['all_exit_wait_ms'] = sum(q['exit_wait_ms'] for q in sessions)
    row['cold_task_ms'] = row.get('reopen', {}).get('task_ms', 0)
    row['sealed_reports'] = len(s['record_hashes'])
    row['record_index_sha256'] = fingerprint(s['record_hashes'])
    row['output_index_sha256'] = fingerprint(read(d / 'output.json'))
    row['case'] = case
    if case in ('a1', 'a2', 'a3'):
        row['model_details'] = model_details(d, case, req)
    if case in ('p1build', 'a3'):
        row['stage_ms'].update(workload_stages(d, case))
    row['started'] = s['started']
    row['ended'] = s['at']
    row['sessions'] = sessions
    row['verification'] = s.get('verification', 'not_required')
    # Keep one detailed session entry, avoiding repetition from the unabridged evidence report.
    row['session'] = {k: row['session'][k] for k in ('task_ms', 'startup_ms', 'elapsed_ms')}
    row.pop('reopen', None)
    if case in ('a1', 'a2'):
        placement_count = 0
        interfaces = 0
        for n, step in enumerate(req['steps'], 1):
            r = read(d / (step['op'] + f'-{n}.json'))
            require(r['mechanical_audit'] == 'pending' and r['config'] == step['config'], 'assembly scope')
            placed = r['placements']
            links = r['interfaces']
            require(all(a['mechanical_evidence'] == 'unverified' for a in placed + links), 'mechanical claim')
            require(all(a['face_pair_checked'] and a['first'] != a['second'] for a in links), 'bad face pair')
            require(len(links) == len(step['mates']), 'interface count')
            placement_count += len(placed)
            interfaces += len(links)
            if case == 'a1':
                require(step['before'] == {'components': 339, 'mates': 732} and
                        step['after'] == {'components': 341, 'mates': 738} and
                        len(step['set']) == 2 and all(a['from'] == 5.5 and a['to'] == 2.5 for a in step['set']),
                        'fork contract')
                require(r['moved'] == 306 and len(r['expected']) == 341 and len(r['names']) == 738
                        and set(r['lost']) == set(step['lost_names']) and len(r['lost']) == 16, 'fork count')
                require(len(step['remove']) == 8 and len(step['insert']) == 10 and len(links) == 22, 'fork changes')
                require({v['mate'] for v in links} == {m['name'] for m in step['mates']}, 'fork mate set')
                require(all(len(r['expected'][x]['pose']) == 12 for x in r['expected']), 'missing pose')
                require(all(link['LeftId'] and link['RightId'] for link in r['links']), 'missing persistence')
            else:
                require(all(a['sw_fully_constrained_verified'] and not a['fixed_position'] for a in placed),
                        'unexpected fix in reassembled components')
        if case == 'a2':
            require(row['mate_types'] == {'0': 210, '1': 237, '3': 9, '5': 18}, 'reconstructed mate types')
        row['mounting'] = dict(placements=placement_count, interfaces=interfaces, evidence='unverified')
    if case == 'p1build':
        require(sum(x['restored_profiles'] for x in sessions) == 35, 'profile restore count')
    if case in ('p1build', 'p7', 'pad'):
        trial_list = []
        for n, step in enumerate(req['steps'], 1):
            r = read(d / (step['op'] + f'-{n}.json'))
            final = r['final']
            require(set(final['units']) == set(final['dims']) and all(k in {'mm', 'count', 'deg'}
                    for k in final['units'].values()), 'unidentified dimension type')
            require(all(q['fixed'] == 0 and q['status'] == 3 for q in final['sketch_data']), 'sketch state')
            require(all(q['restored'] for q in r['runs']), 'trial not restored')
            if case == 'p1build':
                require(step['origin'] and step['reference_sha256'] == r['reference_sha256'], 'part provenance')
                require(digest(d / 'work' / step['reference']) == step['reference_sha256'], 'reference digest')
            if case == 'pad':
                require(len(r['edits']) == 1 and abs(final['dims']['D3@草图2'][1] - 3.3) < 1e-6, 'pad edit')
            for q in r['runs']:
                test = q['trial']
                trial_list.append([test['name'], round(test['from'], 6), round(test['to'], 6)])
        row['trial_digest'] = fingerprint(trial_list)
        if case in ('p7', 'pad'):
            row['trials'] = trial_list
    if case == 'a3':
        info = read(d / 'inspect-1.json')
        require(len(info['records']) == 204 and len({v['file'] for v in info['records']}) == 204, 'deep records')
        require(all(not v['errors'] and not v['mate_errors'] and all(q['status'] == 3 and q['fixed'] == 0
                    for q in v['sketches']) for v in info['records']), 'A3 errors')
        row['external_files'] = sorted(info['dependencies'])
        row['instances_including_subassemblies'] = len(info['instances'])
    if case == 'deps':
        ref = [it['result'] for it in read(d / 'steps.json')]
        require([x['refs_per_pass'] for x in ref] == [[69], [323, 323]], 'reference count')
        require([x['assemblies'] for x in ref] == [1, 15], 'assembly count')
        row['reference_checks'] = ref
    return row


def series_report(label, version):
    require(label.isascii() and label.replace('_', '').replace('-', '').isalnum(), 'series')
    data = read(HOME / 'series' / label / 'report.json')
    require(data['series'] == label and 'failed' not in data and len(data['runs']) == len(data['order']) == 6,
            'series incomplete ' + label)
    require(Counter(data['order']) == Counter({'i': 3, 'd': 3}), 'need three runs per implementation')
    runs = []
    for n, (old, letter) in enumerate(zip(data['runs'], data['order'], strict=True), 1):
        job = f'{label}-{n:02d}{letter}'
        require(old['job'] == job and old['engine'] == ('inproc' if letter == 'i' else 'direct'), 'series order')
        row = extended(job, data['case'], version)
        for k in ('input_sha256', 'steps_sha256', 'results_sha256', 'counts', 'queue_ms', 'elapsed_ms', 'runtime'):
            require(row[k] == old[k], f'series replay mismatch: {job} {k}')
        row['client_ms'] = old['client_ms']
        runs.append(row)
    summary = summarize(runs)
    require(summary == data['matched'], 'different statistics')
    for engine, entry in summary.items():
        subset = [r for r in runs if r['engine'] == engine]
        for key in ('all_startup_ms', 'all_exit_wait_ms', 'cold_task_ms', 'queue_ms', 'copy_ms'):
            vals = [r[key] for r in subset]
            entry[key] = dict(values=vals, median=statistics.median(vals), worst=max(vals))
        entry['stage_medians_ms'] = {key: statistics.median([r['stage_ms'][key] for r in subset])
                                     for key in subset[0]['stage_ms']}
    delta = {}
    for key in ('excluding_queue_ms', 'task_ms', 'cold_task_ms'):
        direct, local = (summary[k][key]['median'] for k in ('direct', 'inproc'))
        if direct:
            delta[key] = dict(saved_ms=direct - local, reduction_percent=round(100 * (1 - local / direct), 3))
    return dict(series=label, case=data['case'], order=data['order'], matched=summary,
                median_changes=delta, runs=runs)


def negative_report(label, version, mixed=False, prefix_only=False):
    require(label.isascii() and label.replace('-', '').isalnum(), 'unexpected test name')
    data = read(HOME / 'negative' / label / 'report.json')
    if prefix_only:
        require([x['job'] for x in data] == [label + '-' + s for s in ('config', 'trial', 'face')] and
                [x['failure'] for x in data] == ['wrong_config', 'value_mismatch', 'face_not_found'], 'partial suite')
    elif mixed:
        require(len(data) == 1 and data[0]['job'] == label + '-checkpoint' and data[0].get('mixed')
                and data[0]['failure'] == 'cancelled', 'missing mixed recovery')
    else:
        require([x['job'] for x in data] == [label + '-' + s for s in ('config', 'trial', 'face', 'checkpoint')],
                'negative suite incomplete')
        require(data[0]['failure'] in ('wrong_config', 'open_failed') and
                [x['failure'] for x in data[1:]] == ['value_mismatch', 'face_not_found', 'cancelled'], 'failure codes')
    checks = []
    for old in data:
        s, d = state(old['job'])
        require(old['source_unchanged'], 'source drift after negative')
        require(all(s['runtime'].get(k) == v for k, v in version.items()), 'wrong negative suite runtime')
        detail = {}
        if old['failure'] != 'cancelled':
            require(s['state'] == 'failed' and s['error']['code'] == old['failure'] and
                    not (d / 'output.json').exists() and not (d / 'saved.json').exists(), 'unexpected publication')
            require(inventory(Path(read(d / 'request.json')['source'])) == read(d / 'input.json'), 'source drift')
            if old['failure'] == 'face_not_found':
                candidate = read(d / 'candidates-1.json')
                require(candidate['good'] == [], 'unexpected selected face')
                detail['selection'] = dict(instance=candidate['name'], failed_spec=candidate['spec'],
                                           local_faces=len(candidate['local_surfaces']), matches=len(candidate['good']),
                                           witness_errors=candidate['witness_errors'])
            if old['failure'] == 'value_mismatch':
                require('part.restored' in (d / 'events.jsonl').read_text('utf-8-sig'), 'trial not restored')
            detail['reason'] = s['error']['message']
            runs = [session_info(d, s['engine'], old['failure'])]
        else:
            require(old['tampered_proof'] == 'checkpoint_record' and not old['writes_repeated'], 'checkpoint')
            require(s['resume_mode'] == 'verify_saved_copy' and s['verification'] == 'verified'
                    and s['number'] == 2 and not (d / 'session.json').exists(), 'invalid recovery')
            verify_files(s, d, version)
            detail['recorded_steps'] = len(read(d / 'steps.json'))
            detail['reopened_steps'] = len(read(d / 'verify/steps.json'))
            if mixed:
                require([i['op'] for i in read(d / 'steps.json')] == ['part', 'inspect', 'part'], 'mixed reports')
                require([i['step'] for i in read(d / 'verify/steps.json')] == [1], 'repeated read-only stages')
            prior = d.parent / 'attempt-001'
            require(read(prior / 'saved.json') == read(d / 'saved.json') and
                    read(prior / 'saved.json')['files'] == read(d / 'output.json'), 'changed saved copy')
            runs = [session_info(prior, s['engine']), session_info(prior / 'verify', s['engine'], 'cancelled'),
                    session_info(d / 'verify', s['engine'])]
        checks.append({**{k: v for k, v in old.items() if k not in ('session', 'reopen')}, 'sessions': runs, 'detail': detail})
    return checks


def observer_cases(label, version):
    """Separate accounting for a test observer that exited while Windows replaced the state file."""
    completed = negative_report(label, version, prefix_only=True)
    job = label + '-checkpoint'
    s, d = state(job)
    verify_files(s, d, version)
    require(s['number'] == 2 and s['prior_state'] == 'needs_review' and s['prior_exit'] == 'clean'
            and s['resume_mode'] == 'verify_saved_copy' and s['verification'] == 'verified', 'incomplete takeover')
    prior = d.parent / 'attempt-001'
    require(read(prior / 'verify/session.json')['task_error']['code'] == 'cancelled', 'no cancellation')
    require(not (d / 'session.json').exists() and read(prior / 'saved.json') == read(d / 'saved.json')
            and read(prior / 'saved.json')['files'] == read(d / 'output.json'), 'takeover repeated write')
    runs = [session_info(prior, s['engine']), session_info(prior / 'verify', s['engine'], 'cancelled'),
            session_info(d / 'verify', s['engine'])]
    completed.append(dict(job=job, failure='cancelled', resumed=s['resume_mode'], writes_repeated=False,
                          source_unchanged=True, sessions=runs, observer_interrupted=True,
                          detail={'observation': 'prior Python monitor hit PermissionError on state.json',
                                  'action': 'separate CLI client cancelled during verify_starting then resumed',
                                  'tampered_proof': 'not_tested_in_this_run'}))
    return completed


def cli_checks(job, kind):
    """Use the same public query path that the two clients call, with no SW calls."""
    import sys
    sys.path.insert(0, str(BIN.parent))
    from swplan import query
    expected = {
        'a1': [('instances', 682), ('mates', 1476), ('placements', 24), ('interfaces', 44)],
        'a2': [('files', 8), ('placements', 210), ('interfaces', 474)],
        'a3': [('files', 204), ('sketches', 492), ('mates', 3707)],
        'p1build': [('files', 36), ('sketches', 108), ('dimensions', 1072), ('trials', 44)],
        'p7': [('files', 5), ('sketches', 14), ('dimensions', 235), ('trials', 5)],
        'pad': [('trials', 1)],
        'deps': [('references', 392)],
    }
    checked = {}
    for n, (topic, count) in enumerate(expected[kind]):
        row = query(job, topic, limit=1, rehash=(n == 0))
        require(row['exit_code'] == 0 and row['total'] == count and row['returned'] == 1, (job, topic, row))
        require(len(row['covered_steps']) and not row['unsealed_records'] and row['checked_records'] > 1,
                f'unsealed query {job}')
        if n == 0:
            require(row['checked_files'] > 0, 'expected rehash')
            checked['rehashed_files'] = row['checked_files']
        checked[topic] = count
    if kind == 'pad':
        row = query(job, 'dimensions', match='D3@草图2', step=1)
        require(row['exit_code'] == 0 and row['total'] == 1, 'dimension filter mismatch')
        value = row['rows'][0]['data']
        require(value['driving'] and value['unit'] == 'mm' and abs(value['value'] - 3.3) < 1e-6, 'wrong readback')
        checked['pad_diameter_mm'] = value['value']
    elif kind == 'a1':
        row = query(job, 'instances', match='接口垫', step=1)
        require(row['exit_code'] == 0 and row['total'] == 2 and all(
            not x['data']['fixed_position'] and len(x['data']['pose']) == 12 for x in row['rows']), 'bad instance query')
        checked['front_pads'] = row['total']
    elif kind == 'a3':
        row = query(job, 'instances', match='雷达', limit=5)
        require(row['total'] >= 5 and row['next_offset'] == 5, 'no instance index')
        checked['instances_matching_radar_substring'] = row['total']
    return checked


def part_table(job, output):
    """Publish the concrete provenance and cold-open counts of one verified P1 replay."""
    import csv
    from br_cases import SIX
    _, folder = state(job)
    manifest = read(folder / 'request.json')
    raw = read(SIX / '核对/整改/设计输入.json')['parts']
    by_file = {record['file']: record for record in raw.values()}
    require(len(by_file) == len(manifest['steps']) == 36, 'missing reference')
    rows = []
    for n, step in enumerate(manifest['steps'], 1):
        source, target = step['reference'], step['file']
        history = by_file[source]
        require(step['op'] == 'build_part' and history['key'] in step['origin'], 'wrong source')
        require(digest(SIX / '原生' / source) == step['reference_sha256'], 'archived reference changed')
        proof = read(folder / f'build_part-{n}.json')
        verified = read(folder / 'verify' / f'checked-{n}.json')
        actual = verified['actual']
        require(verified['file'] == target and verified['hash'] == digest(folder / 'work' / target), 'cold hash')
        require(actual['dims'] == proof['final']['dims'] and all(
            v['status'] == 3 and not v['fixed'] for v in actual['sketch_data']), 'cold dimensions')
        box = actual['box']
        checks = ' / '.join(f"{r['trial']['name']} {r['trial']['from']:g}→{r['trial']['to']:g}→原值"
                            for r in proof['runs'])
        require(all(r['restored'] for r in proof['runs']), 'unrestored dimension')
        record = [job, n, history['key'], '原样复用' if step['copy'] else '按存档参数重建',
                  'BR_v4.1.6_安装复核/原生/' + source, step['reference_sha256'], history['mode'],
                  '高风险历史来源，仅作回归' if '自画' in history['mode'] else '仅作回归',
                  history['change'], target, verified['hash'], actual['config'], step['material'],
                  actual['bodies'], actual['sketches'], sum(bool(v['parent']) for v in actual['sketch_data']),
                  actual['dimensions'], len(proof['runs']), checks, round(actual['volume'], 5),
                  *(round(box[i+3]-box[i], 5) for i in range(3))]
        rows.append(record)
    require([sum(row[k] for row in rows) for k in (13, 14, 15, 16, 17)] == [36, 108, 108, 1072, 44],
            'wrong P1 coverage')
    output.parent.mkdir(parents=True, exist_ok=True)
    with output.open('w', encoding='utf-8-sig', newline='') as file:
        table = csv.writer(file)
        table.writerow(['任务号','步骤','原输入键','本次工序','建模参考件','参考件SHA256','旧版来源原注',
                        '范围','旧版改动原注','本次工位候选文件','冷开SHA256','配置','材料','实体数','全定义草图',
                        '其中吸收草图','尺寸数','还原次数','试改记录','体积mm³','X跨度mm','Y跨度mm','Z跨度mm'])
        table.writerows(rows)
    return dict(job=job, rows=len(rows), sha256=digest(output))


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--series', nargs='*', default=[])
    ap.add_argument('--case', action='append', default=[], metavar='TYPE=JOB')
    ap.add_argument('--guards')
    ap.add_argument('--mixed')
    ap.add_argument('--observer', help='Include the archived monitor interruption and independent takeover')
    ap.add_argument('--cli', action='store_true', help='Exercise the public query CLI once per case type')
    ap.add_argument('--part-table', type=Path, help='CSV of the last verified inproc P1 run')
    ap.add_argument('--out', type=Path)
    args = ap.parse_args()
    version = {k: digest(BIN / f) for k, f in VERSION_FILES.items()}
    groups = [series_report(n, version) for n in args.series]
    singles = []
    for p in args.case:
        kind, job = p.split('=', 1)
        singles.append(extended(job, kind, version))
    negative = negative_report(args.guards, version) if args.guards else []
    if args.mixed:
        negative += negative_report(args.mixed, version, mixed=True)
    if args.observer:
        negative += observer_cases(args.observer, version)
    full = singles + [r for g in groups for r in g['runs']]
    require(full or negative, 'choose at least one series, job or negative suite')
    require(len({x['job'] for x in full}) == len(full), 'job counted twice')
    for case in ('a1', 'a2', 'a3', 'p1build'):
        compare_models([row for row in full if row['case'] == case])
    sessions = sorted([q for row in full + negative for q in row['sessions']], key=lambda x: x['start'])
    for a, b in zip(sessions, sessions[1:]):
        require(datetime.fromisoformat(a['end']) <= datetime.fromisoformat(b['start']), 'overlapping SW sessions')
    s = dict(jobs=len(full), expected_failures=len(negative), sessions=len(sessions),
             observer_interruptions=sum(bool(g.get('observer_interrupted')) for g in negative),
             expected_task_errors=sum(bool(q['error']) for q in sessions),
             signalled_clean=sum(q['signalled'] and q['exit'] == '0x00000000' for q in sessions),
             fault_events=sum(q['events'] for q in sessions), checked_options=dict(Counter(
                 ','.join(str(int(v)) for v in q['options']) for q in sessions)),
             flags_restored=sum(q['flag_restored'] == 1 for q in sessions),
             preexisting_sw_sessions=sum(q['prior_processes'] > 0 for q in sessions),
             restored_profile_batches=sum(q['restored_profiles'] for q in sessions),
             restored_assembly_batches=sum(q['restored_batches'] for q in sessions),
             option_ids=[10, 119, 372], overlapping_sessions=0, mechanical_audit='not_run')
    holds = [q['hold_ms'] for q in sessions if q['hold_ms'] is not None]
    if holds:
        s['addin_hold_ms'] = dict(median=statistics.median(holds), max=max(holds))
    result = dict(schema=1, runtime=version, verified=s, series=groups, individual=singles, guards=negative)
    bulk = [item for item in singles if item['case'] == 'a2']
    if len(bulk) > 1:
        require({r['engine'] for r in bulk} == {'inproc', 'direct'}, 'need both engines in A2')
        result['bulk_control'] = summarize(bulk)
    if args.cli:
        selected = {}
        for row in full:
            if row['case'] not in selected or row['engine'] == 'inproc':
                selected[row['case']] = row['job']
        result['query_checks'] = {job: cli_checks(job, case) for case, job in selected.items()}
    if args.part_table:
        sources = [r['job'] for r in full if r['case'] == 'p1build' and r['engine'] == 'inproc']
        require(sources, 'expected an inproc P1 replay')
        result['part_table'] = part_table(sources[-1], args.part_table)
    if args.out:
        args.out.parent.mkdir(exist_ok=True, parents=True)
        args.out.write_text(json.dumps(result, indent=2, ensure_ascii=False) + '\n', encoding='utf-8')
    print(json.dumps(s, ensure_ascii=False))


if __name__ == '__main__':
    main()
