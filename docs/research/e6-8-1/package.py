"""Минимальные первичные файлы для повторного расчёта и полные точки восстановления."""
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED
import sys
from collect import read, sha, DATA
from strategy import selected

FILES='manifest.json scenario.json summary.json economy-diagnostics.json final-state.json commands.jsonl events.jsonl ledger.jsonl resolved-settings.json run-progress.json performance.jsonl research-modifications.json'.split()

def assemble(root,dest):
    with ZipFile(dest,'x',ZIP_DEFLATED,compresslevel=2) as z:
        def add(source,case,checkpoint=True):
            for filename in ['game.json','controllers.json','cost.json',*('run/'+f for f in FILES)]:
                f=source/filename
                if not f.exists() and filename=='run/resolved-settings.json' and 'source' in read(source/'cost.json'):continue
                z.write(f,case+'/'+filename)
            if checkpoint:
                for f in sorted(source.glob('recovery.json*')):
                    if f.suffix=='.bak':continue
                    if f.is_dir():
                        for p in sorted(f.rglob('*')):
                            if p.is_file():z.write(p,case+'/'+p.relative_to(source).as_posix())
                    else:z.write(f,case+'/'+f.name)
        for row in read(DATA/'protocol.json'):
            control='controlSource' in row
            key=row.get('controlSource',row['case'])
            name='control' if control else 'final'
            source=root/name/key
            for f,h in row['files'].items():assert sha(source/'run'/f)==h,(key,f)
            if row['recovery']:assert sha(source/'recovery.json')==row['recovery']
            add(source,name+'/'+key)
            if selected(row['case']):
                for filename in ['decisions-storage.json','decisions.dag.zip']:
                    z.write(source/'run'/filename,name+'/'+key+'/run/'+filename)
        for name in ['E-42-1200-fast','E-42-1200-scientific','L-42-1200-fast','resume','legacy']:
            add(root/'proof2'/name,'proof2/'+name)
        add(root/'resumed24','resumed24',False)
        for name in ('control','final','proof2'):
            for path in sorted((root/name/'profiles').glob('real-v1-15-supply.json')):
                z.write(path,path.relative_to(root).as_posix())
        for path in sorted((root/'scenarios').glob('*.json')):
            if path.name!='diagnose.json':z.write(path,path.relative_to(root).as_posix())
        for path in sorted(DATA.iterdir()):
            if path.is_file():z.write(path,'data/'+path.name)
    with ZipFile(dest) as z:
        assert z.testzip() is None
        print(len(z.namelist()),dest.stat().st_size,sha(dest))

if __name__=='__main__':assemble(*map(Path,sys.argv[1:]))
