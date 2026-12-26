"""Экспорт исходных журналов, решений и контрольных сумм без сборок хоста и промежуточных копий мира."""
import hashlib, gzip, tempfile
from pathlib import Path
import sys
from zipfile import ZipFile, ZIP_DEFLATED, ZIP_STORED
from combine import GROUPS, DATA, DOC, read
from measure import sha
from industrial_recovery import LONG, recovery_files
from overview import build

REQUIRED=['manifest.json','economy-diagnostics.json','events.jsonl','ledger.jsonl','commands.jsonl',
          'summary.json','scenario.json','final-state.json','run-progress.json','performance.jsonl',
          'decisions-storage.json','controllers.json','economy-profile.json','resolved-settings.json',
          'economy-samples.jsonl','commerce.jsonl','agents.csv','labor.csv','metrics.csv','logistics.json',
          'fleet.json','workshops.json','physical-state.json','host-profile.json','development.json','capital-demand.json','production-content.json','decisions.dag.zip']


def pack(root,destination,paired=None):
    index=read(DATA/'protocol.json')
    expected={(c['group'],c['case']):c for c in index if c['group'] in GROUPS}
    expected.update({('verify',k.name):{} for k in (root/'verify').glob('?-*-*-*')})
    for group in ('legacy','recheck','final','final2','checkT'):
        expected.update({(group,k.name):{} for k in (root/group).glob('?-*-*-*')})
    for name in ('resumed','resumedS','resumedT','rescue','rescue100'):
        if (root/name).exists():expected['',name]={}
    if (root/'verifyR').exists():
        expected.update({('verifyR',k.name):{} for k in (root/'verifyR').glob('?-*-*-*')})
        expected['','resumedR']={}
    manifest={}
    with ZipFile(destination,'w',ZIP_DEFLATED,compresslevel=3,allowZip64=True) as z:
        def add(f,name=None):
            key=str(name or f.relative_to(root))
            if key in manifest:return
            compressed=f.with_name(f.name+'.gz')
            if not f.exists() and compressed.exists():
                digest=hashlib.sha256()
                with gzip.open(compressed,'rb') as source, z.open(key,'w',force_zip64=True) as target:
                    while block:=source.read(1024*1024):
                        digest.update(block)
                        target.write(block)
                manifest[key]=digest.hexdigest()
                return
            manifest[key]=sha(f)
            z.write(f,key,compress_type=ZIP_STORED if f.suffix in ('.gz','.zip') else ZIP_DEFLATED)
        for group in GROUPS:
            for file in sorted((root/'evidence'/group).glob('*')):
                if file.suffix in ('.csv','.json'):add(file)
        for (group,name),entry in sorted(expected.items()):
            folder=root/group/name
            meta=read(folder/'cost.json')
            assert meta['exit']==0
            summary=read(folder/'run/summary.json')
            if entry:
                assert all(summary[k]==entry[k] for k in ('stateHash','controllerStateHash'))
                assert meta['dlls']==entry['dlls']
            for f in ['cost.json','game.json','controllers.json']:add(folder/f)
            for f in REQUIRED:
                file=folder/'run'/f
                if '--load' in meta['command'] and f in ('economy-profile.json','resolved-settings.json'):continue
                add(file)
            if '--economy' in meta['command']:
                profile=root/group/'profiles'/Path(meta['command'][meta['command'].index('--economy')+1]).name
                assert sha(profile)==meta['profile']
                add(profile)
            print(group,name,flush=True)
        for file in recovery_files(root/LONG):
            add(file)
        for file in ('log', 'run/recovery-times.jsonl'):
            add(root/LONG/file)
        if paired is not None:
            # Журналы исходного мира и обычного повтора должны совпадать побайтно.
            audit=read(DATA/'paired_upgrade.json')
            for label,variant in [('restore50','I'),('cap50','IV')]:
                folder=paired/label/'run'
                assert read(folder/'summary.json')['stateHash']==audit[variant]['state']
                for file in ('summary.json','manifest.json','run-progress.json','host-profile.json'):
                    add(folder/file,'pair/'+label+'/run/'+file)
                for log,digest in audit[variant]['hashes'].items():
                    file=log+'.jsonl'
                    assert sha(folder/file)==digest
                    if label=='restore50':
                        assert sha(root/LONG/'run'/file)==digest
                    else:
                        add(folder/file,'pair/'+label+'/run/'+file)
            for file in ('final-state.json','economy-diagnostics.json','scenario.json'):
                add(paired/'cap50/run'/file,'pair/cap50/run/'+file)
        for label in ('perfBefore','perfAfter','perfCells'):
            case=root/label
            for file in ('cost.json','run/summary.json','run/host-profile.json','run/performance.jsonl'):
                add(case/file)
            # Во всех трёх опытах файлы одинаковые. Оставляем один экземпляр каждого.
            for f in ('events.jsonl','ledger.jsonl','commands.jsonl'):
                if label=='perfCells':add(case/'run'/f)
                else: assert sha(case/'run'/f)==sha(root/'perfCells/run'/f)
        if (root/'route42').exists():
            for file in ('cost.json','run/summary.json','run/host-profile.json','run/performance.jsonl'):
                add(root/'route42'/file)
        for fault in sorted((root/'faults').glob('R-*-24000-fast')):
            for f in sorted(fault.rglob('*')):
                if f.is_file() and (f.name in ('cost.json','game.json','controllers.json','run-failure.json') or
                        'recovery.json' in str(f.relative_to(fault))):add(f)
        for f in sorted((root/'plants').glob('*.json')):add(f)
        for f in sorted(DATA.iterdir()):
            if f.is_file():add(f,'report/data/'+f.name)
        for ext in ('.md','.py','.html'):
            for f in sorted(DOC.glob('*'+ext)):add(f,'report/'+f.name)
        with tempfile.TemporaryDirectory() as tmp:
            dashboard=Path(tmp)/'DELSK-E6.9.1.html'
            build(DATA,dashboard)
            add(dashboard,dashboard.name)
        z.writestr('SHA256SUMS',''.join(f'{v}  {k}\n' for k,v in sorted(manifest.items())))
    with ZipFile(destination) as result:
        for key,digest in manifest.items():
            with result.open(key) as file:assert hashlib.file_digest(file,'sha256').hexdigest()==digest
        print(len(expected),len(result.infolist()),destination.stat().st_size,sha(destination))


if __name__=='__main__':pack(*map(Path,sys.argv[1:]))
