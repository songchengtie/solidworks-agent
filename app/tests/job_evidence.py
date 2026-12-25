"""Summarize only completed SW jobs with positive handle termination and independently checked writes."""
from __future__ import annotations
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import statistics
import os
import time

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


def require(ok, message):
    if not ok:
        raise ValueError(message)


def fingerprint(data):
    raw = json.dumps(data, ensure_ascii=False, separators=(',', ':'), sort_keys=True)
    return hashlib.sha256(raw.encode('utf-8')).hexdigest()


def phase(folder, engine, failure=None):
    s = read(folder / 'session.json')
    require(s['exit'] == 'clean' and s['exit_signalled'] and s['exit_code'] == '0x00000000', f'exit {folder}')
    require(not (folder / 'postmortem.json').exists(), f'late exit failure {folder}')
    require(s['sw_pid'] not in s['existing'] and s['task'] == ('failed' if failure else 'completed') and not s['fault_events']
            and s['event_check'] == 'read' and s['doc_count'] == 0 and s['cwd_restored']
            and s['options_before'] == s['options_after'], f'session validation {folder}')
    if s['addin']['action'] == 'session_unload':
        require(s['addin']['before'] == s['addin']['restored'] and s['addin']['code'] == 0, 'add-in restore')
    if s['addin']['action'] == 'skip_startup':
        require(s['addin']['before'] == s['addin']['restored_at_start'] == s['addin']['restored'] == 1
                and s['addin']['lease_exit'] == 0, 'startup flag not restored')
        if engine == 'inproc':
            require('Ican工具箱' not in read(folder / 'managed-modules.json'), 'add-in still present')
    data = dict(pid=s['sw_pid'], revision=s['revision'], startup_ms=s['startup_ms'], task_ms=s.get('task_ms'),
                elapsed_ms=s['elapsed_ms'], exit_wait_ms=s['exit_wait_ms'], exit=s['exit_code'],
                signalled=s['exit_signalled'], documents=s['doc_count'], addin=s['addin']['action'],
                options=s['options_after'], events=len(s['fault_events']),
                flag_restored=s['addin'].get('restored'), hold_ms=s['addin'].get('held_ms'))
    if engine == 'inproc':
        w = s['worker']
        if failure:
            require(not w['ok'] and w['error']['code'] == failure and w['pid'] == s['sw_pid'], 'unexpected failure')
            events = [json.loads(line) for line in (folder / 'events.jsonl').read_text('utf-8-sig').splitlines()]
            w = next(e['detail'] for e in events if e['stage'] == 'worker.enter')
        else:
            require(w['ok'], 'failed worker')
        require(w['pid'] == s['sw_pid'] and w['thread'] == w['ui'], 'wrong thread or PID')
        data.update(thread=w['thread'], ui=w['ui'])
    else:
        require(s['command_in_progress'], 'external baseline was not optimized')
    return data


def audit(job, rehash=False):
    base = HOME / 'jobs' / job
    s = read(base / 'state.json')
    require(s['state'] == 'succeeded' and s['id'] == job, f"{job}: {s['state']}")
    d = base / ('attempt-%03d' % s['number'])
    require(d.resolve() == Path(s['attempt']).resolve(), 'attempt mismatch')
    before, after = read(d / 'input.json'), read(d / 'output.json')
    if rehash:
        for name, expected in after.items():
            require(digest(d / 'work' / name) == expected, f'work file changed {name}')
    req = read(d / 'request.json')
    plan = {k: v for k, v in req.items() if k not in ('engine', 'id')}
    if s.get('model_sessions'):
        model = [phase(d / f'segment-{i+1:03d}', s['engine']) for i in range(len(s['model_sessions']))]
        require(len(model) == len(req['steps']) and len({x['pid'] for x in model}) == len(model), 'segmented job')
        summary = dict(pids=[q['pid'] for q in model], task_ms=sum(q['task_ms'] for q in model),
                       startup_ms=sum(q['startup_ms'] for q in model), elapsed_ms=sum(q['elapsed_ms'] for q in model),
                       sessions=model)
    else:
        summary = phase(d, s['engine'])
    row = dict(job=job, attempt=s['number'], input_sha256=fingerprint(before), steps_sha256=fingerprint(plan),
               runtime=s.get('runtime'), engine=s['engine'], elapsed_ms=s['elapsed_ms'], copy_ms=s['copy_ms'],
               queue_ms=s['queue_ms'], files=len(before), changed=len(s['changed']),
               session=summary, mechanical_audit=s['mechanical_audit'])
    steps = read(d / 'steps.json')
    require(len(steps) == len(req['steps']), 'wrong step count')
    cold = {}
    if s.get('saved'):
        require(s['verification'] == 'verified', 'unverified writes')
        row['reopen'] = phase(d / 'verify', s['engine'])
        require(row['reopen']['pid'] not in summary.get('pids', [summary.get('pid')]), 'same process for verify')
        saved = read(d / 'saved.json')
        require(saved['files'] == after and saved['hash'] == s['hash'], 'checkpoint mismatch')
        for name, expected in saved['proofs'].items():
            require(digest(d / name) == expected, f'proof mismatch {name}')
        cold = {r['step']: r['result'] for r in read(d / 'verify/steps.json')}
        require(set(t['file'] for t in cold.values()) == set(s['changed']), 'cold file list')
    else:
        require(before == after, 'unplanned change')
    stages, counts, mate_types = Counter(), Counter(), Counter()
    parts, assemblies, configs = [], [], []
    if cold:
        row["cold_steps_ms"] = [r["total_ms"] for r in read(d / 'verify/steps.json')]
    row["steps_ms"] = [r["total_ms"] for r in steps]
    for item, step in zip(steps, req['steps']):
        n = item['step']
        r = item['result']
        op = step['op']
        require(item['op'] == op and item['file'] == step.get('file'), 'file or operation mismatch')
        stages.update(r.get('timings', {}))
        stages['close'] += item['total_ms'] - item['work_ms']
        if op in ('part', 'build_part'):
            proof = read(d / r['report'])
            f = proof['final']
            require(all(k['status'] == 3 and k['fixed'] == 0 for k in f['sketch_data']), 'sketch status')
            require(len(proof['runs']) == len(step.get('trials', [])) and all(x['restored'] for x in proof['runs']), 'trial count')
            if n in cold:
                checked = read(d / f'verify/checked-{n}.json')
                require(checked['hash'] == after[step['file']] and checked['actual']['dims'] == f['dims'], 'dimensions')
            counts.update(parts=1, sketches=f['sketches'], absorbed=sum(bool(k['parent']) for k in f['sketch_data']),
                          dimensions=f['dimensions'], bodies=f['bodies'], trials=len(proof['runs']))
            if op == 'build_part':
                counts.update(copied=int(step['copy']), generated=int(not step['copy']))
            parts.append([f['config'], f['dims'], [round(v, 5) for v in f['box']], round(f['volume'], 4), f['cylinders']])
        elif op == 'assembly':
            witness = read(d / r['report'])
            expected = step['after']
            v = cold[n]
            require(len(step.get('mates', [])) == len(witness['links']) == v['new_links'] and
                    v['hash'] == after[step['file']] and v['components'] == expected['components']
                    and v['mates'] == expected['mates'], 'assembly readback')
            counts.update(assemblies=1, moved=r['moved'], stationary=r['stationary'], removed=r['removed'],
                          inserted=r['inserted'], deleted_mates=r['lost_mates'], created_mates=r['added_mates'],
                          components=v['components'], mates=v['mates'])
            assemblies.append([r['file'], sorted(witness['names']), sorted(witness['lost'])])
        elif op == 'reassemble':
            witness = read(d / f'reassemble-{n}.json')
            v = cold[n]
            require(witness['stats'] == v and len(step['mates']) == v['new_links']
                    and len(step['replace']) == v['rebuilt_components'], 'reassembly readback')
            counts.update(assemblies=1, inserted=v['rebuilt_components'], created_mates=v['new_links'])
            mate_types.update(str(recipe['type']) for recipe in witness['recipes'])
            assemblies.append([v['file'], sorted(witness['names'])])
        elif op == 'inspect':
            counts.update(r['totals'])
            configs.append(r['totals'])
    row.update(counts=dict(counts), stage_ms=dict(stages), mate_types=dict(mate_types),
               results_sha256=fingerprint([parts, assemblies, configs]))
    return row

def summarize(rows):
    matched = {}
    if len(rows) > 1:
        for k in ('input_sha256', 'steps_sha256', 'results_sha256', 'counts'):
            require(all(row[k] == rows[0][k] for row in rows), f'workloads differ: {k}')
    for engine in sorted({r['engine'] for r in rows}):
        subset = [r for r in rows if r['engine'] == engine]
        stats = {'runs': len(subset)}
        for key in ('elapsed_ms', 'excluding_queue_ms', 'task_ms', 'client_ms'):
            if key == 'task_ms':
                vals = [r['session'][key] for r in subset]
            elif key == 'excluding_queue_ms':
                vals = [r['elapsed_ms']-r['queue_ms'] for r in subset]
            else:
                vals = [r[key] for r in subset if key in r]
            if vals:
                stats[key] = dict(values=vals, median=statistics.median(vals), worst=max(vals))
        matched[engine] = stats
    return matched


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('jobs', nargs='+')
    parser.add_argument('--rehash', action='store_true')
    parser.add_argument('--compare', action='store_true')
    parser.add_argument('--out', type=Path)
    args = parser.parse_args()
    rows = [audit(job, args.rehash) for job in args.jobs]
    data = dict(runs=rows, matched=summarize(rows) if args.compare else {})
    if args.out:
        args.out.write_text(json.dumps(data, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(json.dumps(data['matched'] or [{'job': row['job'], 'counts': row['counts']} for row in rows],
                     ensure_ascii=False))


if __name__ == '__main__':
    main()
