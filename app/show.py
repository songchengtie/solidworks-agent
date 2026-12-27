"""离线阅读 swjob 的测量记录。只有 swplan.query 和 brief，不会启动 SolidWorks。"""
from __future__ import annotations

import argparse
import sys
from swplan import check_id, command, query


def num(v):
    if v is None:
        return '未知'
    if abs(v) < 0.0000005:
        return '0'
    return f'{v:.6f}'.rstrip('0').rstrip('.')


def names(rows):
    return '、'.join(s for s in rows if s) or '未记录'


def require(result):
    if result['exit_code']:
        error = result.get('error') or {}
        raise ValueError(f"{error.get('code', '查询失败')}　{error.get('message', '')}")
    return result


def finding(row):
    d = row['data']
    label = {
        'rebuild_failed': '重建失败', 'mate_error': '配合错误', 'mate_warning': '配合警告',
        'feature_error': '特征错误', 'feature_warning': '特征警告',
        'fixed_relation': '有固定关系，需核用途', 'sketch_relations_unknown': '草图关系未核实',
        'sketch_not_fully_defined': '草图未通过完全定义检查',
        'selected_bore_out_of_reach': '实体够不到所选孔', 'unknown': '未核实'
    }.get(d['reason'], d['reason'])
    if 'code' in d:
        label += f" {d['code']}"
    if 'status' in d:
        label += f"（状态 {d.get('status')}，固定关系 {d.get('fixed_relations')}）"
    if 'field' in d:
        label += ' ' + d['field']
    if 'solid_gap_mm' in d:
        label += f"，轴向还差 {num(d['solid_gap_mm'])} mm，仅针对所选孔"
    text = f"  {label}　{row['file']} [{d['config']}] / {row['name']}"
    if d.get('ends'):
        text += '　' + names(d['ends'])
    return text


def movement(d):
    changes = [x['component'] + ' ' + num(x['angle_deg']) + '°' if x['angle_deg'] is not None
               else x['component'] + '（非同轴或有平移）' for x in d['changes'] if x['component'] != d['driver']]
    extra = '　其他件运动 ' + names(changes) if changes else '　未测到其他顶层件随动'
    if d.get('observed'):
        extra += '　孔轴偏移 ' + names(num(h['offset_mm']) for h in d['observed']) + ' mm'
    if d.get('residual'):
        extra += '　反向恢复有残差，丢弃副本内的更改后重新打开核对'
    return f"  {d['name']}　要求 {num(d['requested_deg'])}°，实测 {num(d['actual_deg'])}°" + extra


def probe(d):
    warnings = sum(bool(x.get('warning')) for x in d['errors'])
    result = '重建成功' if d['rebuilt'] else '重建失败'
    issue = f"{result}，{len(d['errors']) - warnings} 个错误，{warnings} 个警告"
    pairs = f"{d['aligned']}/{d['count']} 同轴，最大偏心 {num(d['max_offset_mm'])} mm"
    if 'radial_overlap' in d:
        pairs += f"，超出径向余量 {d['radial_overlap']} 处，未测得 {d['unknown']} 处"
    if 'edit' in d:
        e = d['edit']
        pairs += f"，{e['name']} 从 {num(e['from'])} 改到 {num(e['to'])} {e['unit']}，{d['moved']} 件随动"
    return f"  {d['name']}　{issue}。试改时 {pairs}。{'已还原' if d['restored'] else '未核实还原'}"


def bore(d):
    ctr = ', '.join(map(num, d['local_center_mm']))
    mates = names(d['concentric_mates']) if d.get('concentric_mates') else '未记录该孔的同心配合'
    occurrence = d['name'] if '/' in d['name'] else d['assembly'] + ' / ' + d['name']
    yield f"  {occurrence}　局部孔心 ({ctr}) mm，Ø{num(d['diameter_mm'])}　{mates}"
    if not d.get('shafts'):
        yield '    没有测得可唯一关联的轴，随动未知'
    for shaft in d.get('shafts', []):
        yield (f"    {shaft['component']}　经 {shaft.get('via') or '未记录的中间件'}"
               f"　径向余量 {num(shaft.get('radial_clearance_mm'))} mm，轴向重叠 {num(shaft.get('axial_overlap_mm'))} mm")


def lines(opt):
    job = check_id(opt.job)
    brief = require(command('brief', job))
    if brief['state'] != 'succeeded':
        msg = f"{job}　{brief['state']}　{(brief.get('error') or {}).get('message', brief['next'])}"
        if brief.get('feedback') or brief['state'] in ('failed', 'needs_review'):
            msg += f"\n  提示：可运行 swmodel.cmd feedback --job {job} 生成脱敏 Issue/PR 草稿。"
        raise ValueError(msg)
    first = require(query(job, 'steps', limit=100, current=not opt.archive, rehash=not opt.archive))
    if opt.archive:
        yield '历史记录模式。未核对当前输入和工作副本，不能据此判断当前文件。'
    else:
        yield f"已核对 {first['checked_inputs']} 份任务输入和 {first['checked_files']} 份工作文件。"
    yield f"{job}　用时 {num(brief['elapsed_ms']/1000)} 秒，含排队 {num((brief['queue_ms'] or 0)/1000)} 秒"
    if first['unsealed_records']:
        yield '此旧存档有未封存的记录。'
    if first['next_offset'] is not None:
        yield '仅显示前 100 个步骤。完整清单可用 swjob.cmd query 的 --offset 翻页。'

    filters = {k: getattr(opt, k) for k in ('file', 'config', 'feature', 'dimension') if getattr(opt, k)}

    def get(topic, **params):
        return require(query(job, topic, limit=opt.limit, **params))

    def more(res):
        if res['next_offset'] is not None:
            yield f"  当前显示 {res['returned']}/{res['total']} 条，可增加 --limit，或用 swjob.cmd query {job} {res['topic']} 翻页。"

    for row in first['rows']:
        d, op = row['data'], row['op']
        label = f"第 {row['step']} 步　{row['file'] or op}"
        if op == 'trace':
            t = d['totals']
            yield label + f" [{d['config']}]　" + ('重建成功' if d['rebuilt'] else '重建失败')
            yield (f"  本次选取 {t['selected']} 个文件与配置组合，{t['features']} 个特征，{t['dimensions']} 个尺寸，"
                   f"{t['sketches']} 张草图。{t['undefined']} 张未通过完全定义检查，{t['fixed_relations']} 条固定关系。")
            yield (f"  记录 {t['instances']} 个实例，扫描 {t['scanned_mates']} 条配合，"
                   f"实测 {t['measured_mates']} 条，逐条复用 {t.get('partial_reused_mates', 0)} 条，"
                   f"整组复用 {t.get('group_reused_mates', 0)} 条，保留 {t['mates']} 条。"
                   f"范围内有 {t['mate_errors']} 个配合错误，{t['feature_errors']} 个特征错误，{t.get('axial_gaps', 0)} 处轴向够不到所选孔，{t['issues']} 项读取异常。")
            if t['undefined'] or t['mate_errors'] or t['feature_errors'] or not d['rebuilt']:
                yield '  存在未通过的项目，不能据此作为建模范本。'
            if not filters:
                found = get('findings', step=row['step'])
                for detail in found['rows']:
                    yield finding(detail)
                yield from more(found)
        elif op in ('turn', 'probe', 'pattern'):
            yield label
            if op == 'pattern':
                yield f"  {d['components']} 个组件，{d['mates']} 条配合，基线检查 {d['fits']} 组孔轴。"
                aligned = get('fits', step=row['step'])
                if aligned['total'] == aligned['returned'] == d['fits']:
                    rows = [r['data']['fit'] for r in aligned['rows']]
                    yield f"  原间距下 {sum(r['state']=='aligned' for r in rows)}/{len(rows)} 同轴，{sum(r.get('seat_witnesses')==4 for r in rows)} 组通过座面四点检查。"
            tests = get('probes', step=row['step'])
            for case in tests['rows']:
                yield movement(case['data']) if op == 'turn' else probe(case['data'])
            yield from more(tests)
            if op == 'turn':
                yield '  以上仅为后台装配求解与重建后的位姿。未测到随动的传动关系仍须复核，齿面接触未验证。'
        elif op == 'stock':
            yield f"{label}　已测量 {d['stock']} 种，未核实螺距、等级和采购规格。"
            stock = get('stock', step=row['step'])
            for item in stock['rows']:
                m = item['data']['measured']
                grip = '不带螺母' if not m['nut'] else '夹厚 ' + num(m['grip_mm']) + ' mm'
                yield f"  {grip}　{item['file']} [{m['config']}]"
            yield from more(stock)
        elif op == 'assembly':
            yield f"{label}　{d['components']} 个组件，{d['mates']} 条配合，复用已核规格件 {d.get('reused', 0)} 个。"
        elif op in ('part', 'build_part'):
            yield f"{label}　{d['sketches']} 张草图，{d['dimensions']} 个尺寸，{d['trials']} 次试改。"
        elif op == 'inspect':
            t = d['totals']
            yield f"{label}　{t.get('leaves', '未知')} 个叶实例，{t.get('mates', '未知')} 条配合，{t.get('sketches', '未知')} 张草图。"
        else:
            yield f"{label}　{op}，请用 swjob.cmd query {job} steps 查明细。"

    if filters:
        if opt.feature:
            details = get('features', **filters)
            for row in details['rows']:
                r = row['data']
                parent = names(x['name'] for x in (r.get('parents') or []))
                child = names(x['name'] for x in (r.get('children') or []))
                yield f"{row['file']} [{r['config']}] / {row['name']}　{r['kind']}　父特征 {parent}，子特征 {child}"
            if not details['total']:
                yield '当前记录未查到指定特征，注意核对文件、配置和读取范围。'
            yield from more(details)
        dims = get('dimensions', **filters)
        for row in dims['rows']:
            r = row['data']
            mode = {True: '驱动', False: '非驱动'}.get(r.get('driving'), '驱动状态未知')
            label = '副本最终值' if brief['saved'] and row['op']=='part' else f"第 {row['step']} 步"
            yield (f"  {label}　{row['file']} [{r.get('config')}] / {row['name']}　"
                   f"{num(r.get('value'))} {r.get('unit', '未知')}　{mode}")
        if not dims['total']:
            yield '当前记录未查到匹配尺寸。'
        yield from more(dims)
        changes = get('controls', **filters)
        for row in changes['rows']:
            r = row['data']
            effect = dict(center_x='圆心 X', center_y='圆心 Y', center_z='圆心 Z', diameter='直径').get(r['effect'])
            detail = effect + '变化 ' + num(r['change_mm']) + ' mm' if effect else '未能唯一归因到单个圆柱面'
            yield f"  试改 {row['name']} 从 {num(r['from'])} 到 {num(r['to'])} {r['unit']}，{detail}。{'本次试改已还原' if r['restored'] else '还原未核实'}"
        yield from more(changes)
        links = get('impact', **filters)
        bores = [x['data'] for x in links['rows'] if x['data'].get('kind') == 'bore']
        for item in bores:
            yield from bore(item)
        if not bores:
            yield '当前页没有匹配的孔位实测记录，装配影响未知。'
        else:
            yield '孔轴关联来自基线几何和配合，改距后的实际随动需另做装配试改。'
        yield from more(links)

    if brief['saved']:
        cold = get('reopen')
        yield (f"仅写工作副本 {brief['changed_count']} 份，已核对 {cold['total']} 条独立复开记录。" if cold['total']
               else f"副本已保存，复开标记 {brief['verification']}，当前存档缺少独立复开明细。")
    yield '结果仅覆盖本次测量，不作建模交付或实物安装放行。'


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('job', help='任务号')
    which = p.add_mutually_exclusive_group()
    which.add_argument('--feature', default='', help='精确特征名')
    which.add_argument('--dimension', default='', help='精确尺寸名，如 D1@草图2')
    p.add_argument('--file', default='', help='限定特征或尺寸所在文件，含后缀')
    p.add_argument('--config', default='', help='限定特征或尺寸所在配置')
    p.add_argument('--limit', type=int, default=12, help='每组最多显示 1 到 100 条，默认 12')
    p.add_argument('--archive', action='store_true', help='只读历史记录，跳过当前输入和输出校验')
    opt = p.parse_args()
    if (opt.file or opt.config) and not (opt.feature or opt.dimension):
        p.error('--file、--config 与 --feature 或 --dimension 搭配使用')
    if not 1 <= opt.limit <= 100:
        p.error('--limit 范围为 1 到 100')
    try:
        print('\n'.join(lines(opt)))
    except (ValueError, OSError, KeyError, TypeError) as exc:
        print(f'无法生成完整摘要。{exc}', file=sys.stderr)
        return 2
    return 0


if __name__ == '__main__':
    sys.exit(main())
