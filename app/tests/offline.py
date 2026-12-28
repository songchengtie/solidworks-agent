"""Offline CLI checks. Uses a private, already-held lock. Never opens SOLIDWORKS."""
from __future__ import annotations
import argparse
from copy import deepcopy
import json
import msvcrt
import os
from pathlib import Path
import subprocess
import tempfile
import time
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from swplan import Job, change, pose, query
from unittest.mock import patch


def test_record_comparison(check):
    """Challenge the published comparison without touching a CAD file or existing proof."""
    from report import compare_models, model_details

    def snapshot(data, case='a1'):
        op = 'assembly' if case == 'a1' else 'inspect'
        with patch('report.read', return_value=data):
            return dict(job='fixture', model_details=model_details(Path('.'), case, {'steps': [{'op': op}]}))

    def mismatch(label, base, changed, case='a1'):
        try:
            compare_models([base, snapshot(changed, case)])
        except ValueError as e:
            check(label, str(e).startswith('model_details differs:'), str(e))
        else:
            raise AssertionError('comparison missed ' + label)

    def instance(i):
        return dict(file='P.SLDPRT', config='默认', fixed_position=False,
                    pose=[1, 0, 0, 0, 1, 0, 0, 0, 1, i, 0, 0])

    data = dict(expected={f'P-{i}': instance(i) for i in range(682)},
                interfaces=[dict(mate=str(i), kind='coincident', first=f'P-{i}', second='P-45',
                                 nominal_distance_mm=0) for i in range(44)])
    before = snapshot(data)
    data['interfaces'].reverse()
    data['expected'] = dict(reversed(data['expected'].items()))
    check('comparison_ignores_order', snapshot(data) == before)
    for field, value in [('file', 'Q.SLDPRT'), ('config', '备用'), ('fixed_position', True)]:
        other = deepcopy(data)
        other['expected']['P-2'][field] = value
        mismatch('comparison_changed_' + field, before, other)
    other = deepcopy(data)
    other['expected']['P-2']['pose'][11] = 0.01
    mismatch('comparison_translation', before, other)
    other = deepcopy(data)
    other['expected']['P-2']['pose'][:9] = [0, 1, 0, -1, 0, 0, 0, 0, 1]
    mismatch('comparison_rotation', before, other)
    data['interfaces'][0]['second'] = 'P-46'
    mismatch('comparison_mate_endpoint', before, data)

    data = dict(instances=[dict(name=f'P-{i}', **instance(i)) for i in range(1840)],
                records=[dict(file=f'P{i}.SLDPRT', config='默认', features=5, mates=[], dependencies=[],
                              sketches=[dict(name='草图1', parent='拉伸1', status=3, fixed=0)]) for i in range(204)])
    before = snapshot(data, 'a3')
    data['records'][0]['sketches'][0]['parent'] = '拉伸2'
    mismatch('comparison_sketch_parent', before, data, 'a3')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--exe', type=Path, default=Path(__file__).resolve().parents[1] / 'bin/swjob.exe')
    args = parser.parse_args()
    exe = str(args.exe.resolve(strict=True))
    results = []

    def check(label, cond, actual=None):
        if not cond:
            raise AssertionError((label, actual))
        results.append(label)

    def command(*items, ok=(0,)):
        result = subprocess.run([exe, *map(str, items), '--json'], capture_output=True, timeout=20, env=env)
        data = json.loads(result.stdout.decode('utf-8-sig'))
        if result.returncode not in ok:
            raise AssertionError((items, result.returncode, data, result.stderr[-400:]))
        return data

    def put(data):
        path = tmp / (data['id'].strip('./\\').replace('/', '_') + '.json')
        path.write_text(json.dumps(data, ensure_ascii=False), encoding='utf-8')
        return path

    def reject(label, case, code):
        o = command('plan', put(case), ok=(2,))
        check(label, o['state'] == 'rejected' and o['error']['code'] == code, o)

    def queued(ident):
        for _ in range(60):
            state = command('status', ident, ok=(0, 2))
            if state['state'] == 'queued':
                return state
            if state['state'] not in ('rejected', 'preparing'):
                raise AssertionError(state)
            time.sleep(.1)
        raise TimeoutError(ident)

    with tempfile.TemporaryDirectory(prefix='swjob-cli-') as tmpdir:
        tmp = Path(tmpdir)
        lock = tmp / '.sw_lock'
        env = dict(os.environ, SWJOB_HOME=str(tmp / 'out'), SWLIB_LOCK_FILE=str(lock), SWJOB_OFFLINE_ONLY="1")
        (tmp / '原生').mkdir()
        for name in ('A.SLDASM', 'P.SLDPRT', '~$A.SLDASM', 'memo.txt'):
            (tmp / '原生' / name).write_bytes(b'Offline only')
        base = dict(id='case_ok', schema=1, units='mm-deg', source='原生', steps=[{'op': 'empty'}])
        a = dict(op='assembly', file='A.SLDASM', config='默认', before=dict(components=1, mates=0),
                 after=dict(components=2, mates=1),
                 bind=[dict(key='base', name='P-1', file='P.SLDPRT', config='默认')],
                 mates=[dict(name='join', kind='coincident',
                             a=dict(key='base', normal=[0,0,1], witness=[0,0,0]),
                             b=dict(key='added', normal=[0,0,-1], witness=[0,0,0]))],
                 insert=[dict(key='added', file='P.SLDPRT', config='默认',
                    pose=[0, 1, 0, -1, 0, 0, 0, 0, 1, 0, 5, -3])])
        metadata = command('doctor')
        check('installed_2024', metadata['sw_version'].startswith('32.'), metadata)
        if not metadata['inproc_ready']:
            base['engine'] = 'direct'
        info = command('plan', put(base))
        check('inventory_ignores_temporary', info['files'] == 2, info)
        check('pending_geometry', info['geometry'] == 'pending', info)
        check('default_engine', info['engine'] == base.get('engine', metadata['engine_default']), info)
        check('runtime_pinned', info['runtime']['core'] == metadata['core_sha256'], info)
        direct = dict(base, engine='direct')
        check('explicit_direct', command('plan', put(direct))['engine'] == 'direct')
        good = command('plan', put(dict(base, steps=[a])))
        check('rotation_90deg', good['steps'] == ['assembly'], good)
        check('write_preview', good['planned_writes'] == ['A.SLDASM'] and good['cold_reopen'])
        for key, val, code in [('id', '../pass', 'bad_id'), ('id', 'COM1', 'bad_id'), ('units', 'inch', 'bad_schema'),
                               ('schema', 2, 'bad_schema'), ('engine', 'active', 'bad_engine'), ('steps', [], 'bad_batch'),
                               ('steps', [dict(op='macro')], 'unsupported_operation')]:
            reject(code + '_' + str(val), {**base, key: val}, code)
        for key, val, code in [('file', 'absent.SLDASM', 'missing_file'), ('file', '../A.SLDASM', 'unsafe_name'),
                                ('after', dict(components=3, mates=0), 'count_contract')]:
            reject(code, dict(base, steps=[{**a, key: val}]), code)
        placeholder = deepcopy(a)
        placeholder['insert'][0]['installation'] = 'verified'
        reject('unverified_installation', dict(base, steps=[placeholder]), 'installation_claim')
        placeholder['insert'][0]['installation'] = 'placeholder'
        check('placeholder_allowed', command('plan', put(dict(base, steps=[placeholder])))['geometry'] == 'pending')
        for idx, value, name in [(8, -1, 'reflection'), (8, 1.1, 'non_unit')]:
            q = deepcopy(a)
            q['insert'][0]['pose'][idx] = value
            reject(name, dict(base, steps=[q]), 'rotation')
        bad = dict(op='part', file='P.SLDPRT', set=[{'name': 'D1@草图1', 'from': 4, 'to': 4}])
        reject('zero_change', dict(base, steps=[bad]), 'no_change')
        bad['set'][0]['to'] = 5
        bad['set'] *= 2
        reject('duplicate_dimension', dict(base, steps=[bad]), 'duplicate_dimension')
        bad['set'].pop()
        reject('unique_write_target', dict(base, steps=[bad, bad]), 'duplicate_output')
        b = Job('from_python', tmp / '原生', engine='direct')
        b.part('P.SLDPRT', '默认', trials=[change('D1@草图1', 3, 3.2)], edits=[change('D1@草图1', 3, 3.1)])
        rotation = [[0, 1, 0], [-1, 0, 0], [0, 0, 1]]
        check('python_transform', pose(rotation, (0, 5, -3)) == a['insert'][0]['pose'])
        b.assembly('A.SLDASM', '默认', before=(1, 0), after=(2, 1), insert=a['insert'], bind=a['bind'], mates=a['mates'])
        manifest = b.inspect('A.SLDASM', config='默认', deep=True).write(tmp / 'api.json')
        check('python_manifest', command('plan', manifest)['steps'] == ['part', 'assembly', 'inspect'])
        try:
            b.step('empty').write(manifest)
        except FileExistsError:
            check('manifest_retained', len(json.loads(manifest.read_text('utf-8'))['steps']) == 3)
        else:
            raise AssertionError('overwrote an existing manifest')
        check('no_offline_job', not (tmp / 'out/jobs').exists())
        with lock.open('w+b') as lease:
            lease.write(b'\0')
            lease.flush()
            lease.seek(0)
            msvcrt.locking(lease.fileno(), msvcrt.LK_NBLCK, 1)
            check('legacy_byte_lock', command('doctor')['lock_state'] == 'busy')
            tasks = []
            try:
                for job in ('codex_case', 'claude_case'):
                    path = put(dict(base, id=job))
                    tasks.append(subprocess.Popen([exe, 'run', str(path)], env=env,
                                                  stdout=subprocess.PIPE, stderr=subprocess.PIPE))
                    view = queued(job)
                    check('queue_' + job, 'session' not in view and view['queue_live_ms'] >= 0, view)
                stale = tmp / 'out/queue' / ('0' * 19 + '-' + '0' * 32 + '.wait')
                stale.write_text('stale', encoding='utf-8')
                check('fifo_head_skips_stale', command('status', 'codex_case')['ahead'] == 0)
                stale.unlink()
                check('fifo_second', command('brief', 'claude_case')['ahead'] == 1)
                same = command('run', path, ok=(1,))
                check('deduplicated_active', same['state'] == 'queued' and same['number'] == 1, same)
                modified = put(dict(base, id=job, notes='different'))
                collision = command('run', modified, ok=(2,))
                check('id_conflict', collision['error']['code'] == 'id_conflict', collision)
                (tmp / '同名副本').mkdir()
                for f in (tmp / '原生').iterdir():
                    (tmp / '同名副本' / f.name).write_bytes(f.read_bytes())
                new_path = put(dict(base, id=job, source='同名副本'))
                conflict = command('run', new_path, ok=(2,))
                check('same_name_new_root', conflict['error']['code'] == 'id_conflict')
                for job, proc in zip(('codex_case', 'claude_case'), tasks):
                    if job == 'codex_case':
                        # CPython opens without FILE_SHARE_DELETE. Make the atomic replace encounter
                        # a real sharing conflict, release the reader and confirm only the file write retries.
                        path_state = tmp / 'out/jobs' / job / 'state.json'
                        with path_state.open('rb') as observer:
                            command('cancel', job)
                            until = time.monotonic() + 1.5
                            while time.monotonic() < until and not list(path_state.parent.glob('state.json.tmp.*')):
                                time.sleep(.005)
                            time.sleep(.04)
                            check('sharing_retry_pending', proc.poll() is None and
                                  bool(list(path_state.parent.glob('state.json.tmp.*'))) and
                                  json.loads(observer.read())['state'] == 'queued')
                    else:
                        command('cancel', job)
                    out, err = proc.communicate(timeout=15)
                    state = json.loads(out.decode('utf-8-sig'))
                    check('cancel_' + job, proc.returncode == 3 and state['state'] == 'cancelled'
                          and 'session' not in state, (state, err))
                    if job == 'codex_case':
                        check('fifo_advance_after_cancel', command('status', 'claude_case')['ahead'] == 0)
                path = put(dict(base, id=job))
                old = command('run', path, ok=(3,))
                check('deduplicated_terminal', old['state'] == 'cancelled' and old['number'] == 1)
                retry = subprocess.Popen([exe, 'resume', job], env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
                tasks.append(retry)
                for _ in range(60):
                    item = command('status', job)
                    if item['number'] == 2 and item['state'] == 'queued':
                        break
                    time.sleep(.1)
                check('fresh_copy_resume', item['number'] == 2 and item['resume_mode'] == 'fresh_copy'
                      and item['attempt'] != old['attempt'], item)
                command('cancel', job)
                retry.communicate(timeout=15)
                check('old_attempt_retained', (Path(old['attempt']) / 'request.json').exists() and retry.returncode == 3)
                (tmp / '原生/P.SLDPRT').write_bytes(b'source drift')
                collision = command('resume', job, ok=(2,))
                check('input_drift', collision['error']['code'] == 'id_conflict')
            finally:
                for proc in tasks:
                    if proc.poll() is None:
                        for job in ('codex_case', 'claude_case'):
                            command('cancel', job, ok=(0, 2))
                        proc.communicate(timeout=10)
                msvcrt.locking(lease.fileno(), msvcrt.LK_UNLCK, 1)
        check('legacy_release', command('doctor')['lock_state'] == 'free')
        check('no_queue_files', not list((tmp / 'out/queue').glob('*.wait')))
        # Hold the real byte lock of a disposable source, change the waiting copy and
        # confirm rejection before any attempt to start a process.
        for target, expected in (('work/P.SLDPRT', 'work_changed'), ('request.json', 'request_changed')):
            path = put(dict(base, id=expected))
            with lock.open('r+b') as lease:
                msvcrt.locking(lease.fileno(), msvcrt.LK_NBLCK, 1)
                proc = subprocess.Popen([exe, 'run', str(path)], env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
                try:
                    current = queued(expected)
                    with (Path(current['attempt']) / target).open('ab') as stream:
                        stream.write(b' ')
                finally:
                    lease.seek(0)
                    msvcrt.locking(lease.fileno(), msvcrt.LK_UNLCK, 1)
            try:
                output, _ = proc.communicate(timeout=10)
                result = json.loads(output.decode('utf-8-sig'))
                check(expected, proc.returncode == 2 and result['error']['code'] == expected and 'session' not in result, result)
            finally:
                if proc.poll() is None:
                    command('cancel', expected, ok=(0, 2))
                    proc.communicate(timeout=5)
        # Artificial successful record. No SolidWorks is connected by query.
        import hashlib
        job = 'sealed'
        seal_root = tmp / 'out/jobs' / job
        sealed = seal_root / 'attempt-001'
        work = sealed / 'work'
        work.mkdir(parents=True)
        native = work / 'P.SLDPRT'
        native.write_bytes(b'fixture')
        records = {
            'steps.json': [dict(op='part', step=1, file='P.SLDPRT', result=dict(trials=1)),
                           dict(op='inspect', step=2, file='A.SLDASM', result=dict(totals={'docs': 1}))],
            'part-1.json': dict(final=dict(dims={'D1@圆': [2, 4.2], 'D2@圆': [1, 60]},
                   units={'D1@圆': 'mm', 'D2@圆': 'deg'}, config='默认', sketch_data=[]),
                   runs=[dict(trial={'name': 'D1@圆'}, restored=True, delta={})]),
            'inspect-2.json': dict(tree=True, instances=[dict(name='叉-1', fixed_position=True)],
                   records=[dict(file='A.SLDASM', config='默认', features=3, mates=['连接1','连接2'],
                       sketches=[dict(name='草图1', status=3, fixed=0)], errors=[], mate_errors=[], dependencies=[])]),
            'output.json': {'P.SLDPRT': hashlib.sha256(native.read_bytes()).hexdigest()},
        }
        for key, value in records.items():
            (sealed / key).write_text(json.dumps(value, ensure_ascii=False), encoding='utf-8')
        hashes = {key: hashlib.sha256((sealed / key).read_bytes()).hexdigest() for key in records}
        record = dict(id=job, state='succeeded', number=1, work=str(work), attempt=str(sealed), record_hashes=hashes)
        (seal_root / 'state.json').write_text(json.dumps(record), encoding='utf-8')
        data = command('query', job, '--rehash')
        check('query_readonly_rehash', data['total'] == 2 and data['checked_files'] == 1 and data['checked_records'] == 2)
        data = command('query', job, 'dimensions', '--match', '圆', '--limit', 1)
        check('query_page', data['covered_steps'] == [1] and data['total'] == 2 and data['next_offset'] == 1 and
              data['rows'][0]['data']['driving'] and data['rows'][0]['data']['unit'] == 'mm')
        data = command('query', job, 'dimensions', '--offset', 1)
        check('query_second_page', not data['rows'][0]['data']['driving'] and
              data['rows'][0]['data']['unit'] == 'deg' and data['next_offset'] is None)
        with patch.dict(os.environ, env):
            projection = query(job, 'dimensions', step=1, match='D1@圆', rehash=True, exe=Path(exe))
            check('python_query', projection['exit_code'] == 0 and projection['total'] == 1
                  and projection['rows'][0]['data']['value'] == 4.2 and projection['checked_files'] == 1)
        check('query_reference_frame', command('query', job, 'instances', '--match', '叉')['total'] == 1)
        check('query_mate_step', command('query', job, 'mates', '--step', 2)['total'] == 2)
        check('query_uncovered', command('query', job, 'mates', '--step', 1)['covered_steps'] == [])
        check('query_sketch', command('query', job, 'sketches')['rows'][0]['data']['sketch']['status'] == 3)
        check('query_trial', command('query', job, 'trials')['rows'][0]['data']['restored'])
        check('query_missing_step', command('query', job, '--step', 4, ok=(2,))['error']['code'] == 'no_step')
        check('query_bad_page', command('query', job, '--limit', 0, ok=(2,))['error']['code'] == 'usage')
        check('query_bad_topic', command('query', job, 'xyz', ok=(2,))['error']['code'] == 'unknown_topic')
        native.write_bytes(b'changed')
        check('query_stale_output', command('query', job, '--rehash', ok=(2,))['error']['code'] == 'output_changed')
        with (sealed / 'part-1.json').open('ab') as stream:
            stream.write(b'\n')
        check('query_stale_report', command('query', job, 'dimensions', ok=(2,))['error']['code'] == 'record_changed')
        check('query_cancelled', command('query', 'codex_case', ok=(2,))['error']['code'] == 'not_ready')
    test_record_comparison(check)
    print(json.dumps({'passed': len(results), 'checks': results}, ensure_ascii=False))


if __name__ == '__main__':
    main()
