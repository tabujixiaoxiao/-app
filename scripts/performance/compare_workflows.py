"""Produce the requested three-phase table from complete, matching device reports."""
import argparse
import csv
import io
import json
import pathlib
import statistics

parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('--baseline',type=pathlib.Path,required=True)
parser.add_argument('--optimized',type=pathlib.Path,required=True)
parser.add_argument('--output',type=pathlib.Path,required=True)
parser.add_argument('--rounds',type=int,default=3)
parser.add_argument('--selection-file',type=pathlib.Path,help='Audited inclusion list and logical rounds for a documented replacement trial.')
args=parser.parse_args()
selection=json.loads(args.selection_file.read_text(encoding='utf-8')) if args.selection_file else None

def load(root,optimized=False):
    reports=[]
    for path in root.rglob('PhotoTime-performance-*.json'):
        report=json.loads(path.read_text(encoding='utf-8-sig'))
        run=report['Run']
        assert run['State']=='Completed' and not run['Incomplete'] and run['DroppedSamples']==0,path
        assert run['Failed']==run['Cancelled']==run['RestoreFailed']==0,path
        if run['Spec']['Kind'] not in ('Scan','Review','Modify'):continue
        count=run['Scanned'] if run['Spec']['Kind']=='Scan' else run['Pending']
        assert count in (100,1000),path
        if run['Spec']['Kind']!='Scan':assert run['Succeeded']==count,path
        if run['Spec']['Kind']=='Modify':assert run['Restored']==count,path
        reports.append(report)
    if optimized and selection:
        included=set(selection['optimizedIncludedRunIds'])
        excluded={entry['runId'] for entry in selection['excluded']}
        actual={r['Run']['Id'] for r in reports}
        assert included.isdisjoint(excluded) and actual==included|excluded,'Unaccounted reports in audited selection'
        assert all(entry['reasonCode']=='ForegroundChanged' for entry in selection['excluded'])
        reports=[r for r in reports if r['Run']['Id'] in included]
    assert reports,root
    assert len({r['Run']['Device']['BuildFingerprint'] for r in reports})==1,root
    return reports

old,new=load(args.baseline),load(args.optimized,True)
def logical_round(report):
    return (selection or {}).get('logicalRoundByRunId',{}).get(report['Run']['Id'],report['Run']['Spec']['Configuration']['Round'])
assert {r['Run']['Device']['AppVersion'] for r in old}=={'0.1.4'},'Reference version mismatch'
assert {r['Run']['Device']['AppVersion'] for r in new}=={'0.1.5'},'Optimized version mismatch'
pipeline=args.baseline.parent.parent/'pipeline-state.json'
if pipeline.exists():
    assert not json.loads(pipeline.read_text()).get('conditionsWarning'),'Screen-state change requires review before accepting controlled comparison'
for directory in (args.baseline,args.optimized):
    environment=directory/'end-environment.json'
    if environment.exists():
        conditions=json.loads(environment.read_text())
        assert conditions['wakefulness']=='Awake' and conditions['lowPower']=='0' and conditions['usbPowered'], 'End conditions require review'
def key(r):
    run=r['Run'];return (run['Scanned'] if run['Spec']['Kind']=='Scan' else run['Pending'],run['Spec']['Kind'])

assert {key(r) for r in old}=={key(r) for r in new},'Missing matching phase/count'
rows=[]
for count,kind in sorted({key(r) for r in old}):
    a=sorted((r for r in old if key(r)==(count,kind)),key=logical_round);b=sorted((r for r in new if key(r)==(count,kind)),key=logical_round)
    assert len(a)==len(b)==args.rounds,(count,kind)
    for group in (a,b):
        assert {logical_round(r) for r in group}==set(range(1,args.rounds+1))
    specs=[r['Run']['Spec'] for r in a+b]
    assert len({s['DatasetId'] for s in specs})==1
    assert len({s['Driver'] for s in specs})==1
    devices=[r['Run']['Device'] for r in a+b]
    assert len({(d['Model'],d['SystemVersion'],d['RuntimeVersion']) for d in devices})==1
    assert len({r['Run']['KnownBytes'] for r in a+b})==1
    if kind=='Modify':
        for group,expected in ((a,count),(b,1)):
            assert all(sum(s['Stage']=='BackupInventory' and not s['DuringRestore'] for s in r['Stages'])==expected for r in group)
    x=statistics.median(r['Run']['ElapsedMs'] for r in a);y=statistics.median(r['Run']['ElapsedMs'] for r in b)
    rows.append({'count':count,'kind':kind,'baselineMedianSeconds':x/1000,'optimizedMedianSeconds':y/1000,
                 'timeReductionPercent':(1-y/x)*100,'baselineSamplesSeconds':[r['Run']['ElapsedMs']/1000 for r in a],
                 'optimizedSamplesSeconds':[r['Run']['ElapsedMs']/1000 for r in b],
                 'baselineThroughput':count*1000/x,'optimizedThroughput':count*1000/y})

for group in (old,new):
    for count in (100,1000):
        for round in range(1,args.rounds+1):
            triplet=[r for r in group if key(r)[0]==count and logical_round(r)==round]
            assert len(triplet)==3 and len({r['Run']['Spec']['WorkflowId'] for r in triplet})==1,'Mixed phases from different workflows'

labels={'Scan':'加载图片（扫描/建立清单）','Review':'读取有效时间（原始时间读取及筛选）','Modify':'处理图片（备份、修改、校验、相册同步）'}
device=old[0]['Run']['Device']
lines=['# PhotoTime 0.1.4 → 0.1.5 真机对照','',
       f"设备：{device['Manufacturer']} {device['Model']} / Android {device['SystemVersion']}；每组 {args.rounds} 轮取中位数。",'',
       '|图片数|项目|0.1.4 耗时|0.1.5 耗时|耗时减少|','|---:|---|---:|---:|---:|']
for count in sorted({r['count'] for r in rows}):
    for kind in ('Scan','Review','Modify'):
        r=next(r for r in rows if r['count']==count and r['kind']==kind)
        lines.append(f"|{count}|{labels[kind]}|{r['baselineMedianSeconds']:.3f} 秒|{r['optimizedMedianSeconds']:.3f} 秒|{r['timeReductionPercent']:+.2f}%|")
lines+=['','正值表示耗时减少，负值表示耗时增加。加载不包含滚动缩略图、界面布局、用户选择和确认；处理不包含测试后的还原。',
        '本次只优化备份空间统计；加载和读取筛选算法未改动，其小幅差异不能直接视为优化收益。未清理系统缓存。',
        '0.1.4 对照包保留原有逐张遍历备份目录的算法，仅补同口径测量入口及细分计时；0.1.5 每批首次统计后累加，下一批重新统计。',
        '完整备份、SHA-256 回读、源文件冲突检查、串行写入及撤销流程均保留。每轮最后均已恢复，所有修改/还原均验证成功。','',
        '测试持续保留历史备份，因此新版测试开始时已有更多备份；未宣称两边库存大小相同。此表反映持续使用场景，实际速度仍受图片内容和存储设备影响。','',
        '## 构建标识','',f"旧版：`{old[0]['Run']['Device']['BuildFingerprint']}`",'',
        f"新版：`{new[0]['Run']['Device']['BuildFingerprint']}`",'','## 逐轮数据','',
        '|图片数|项目|旧版每轮秒数|新版每轮秒数|','|---:|---|---|---|']
for r in rows:
    lines.append(f"|{r['count']}|{labels[r['kind']]}|{' / '.join(f'{v:.3f}' for v in r['baselineSamplesSeconds'])}|{' / '.join(f'{v:.3f}' for v in r['optimizedSamplesSeconds'])}|")
if selection:
    lines+=['','## 受干扰轮次与补测','',
            '新版原 1000 张第 3 轮出现 USB 连接设置页占用前台，处理耗时 423.563 秒。整轮仍完成并全部还原；三个阶段原报告均保留，不计入正式三轮统计。',
            '同一安装包随后独立补测一次完整三阶段流程，作为逻辑第 3 轮；其原始配置仍为第 1/1 轮，未修改原报告。纳入/排除的匿名报告编号及原因见 selection-manifest.json。',
            '补测在稍后的独立时段进行，设备温度和电量与此前不同；系统缓存及历史备份未清理。此结果适用于本设备测试集，不能视为严格恒温实验或其他设备的速度保证。']
args.output.parent.mkdir(parents=True,exist_ok=True)
args.output.write_text('\n'.join(lines)+'\n',encoding='utf-8')
args.output.with_suffix('.json').write_text(json.dumps({'formatVersion':1,'rounds':args.rounds,'comparisons':rows,
    'selectionApplied':selection is not None,'includedRunIds':{'baseline':[r['Run']['Id'] for r in old],'optimized':[r['Run']['Id'] for r in new]},
    'excluded':selection['excluded'] if selection else []},ensure_ascii=False,indent=2),encoding='utf-8')
table=io.StringIO(newline='');writer=csv.DictWriter(table,fieldnames=[k for k in rows[0] if 'Samples' not in k]);writer.writeheader()
writer.writerows({k:v for k,v in r.items() if 'Samples' not in k} for r in rows)
args.output.with_suffix('.csv').write_text(table.getvalue(),encoding='utf-8-sig')
print('\n'.join(lines[:8+len(rows)]))
