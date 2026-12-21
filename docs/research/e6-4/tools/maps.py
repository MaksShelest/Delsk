"""Проверка разрешения мира и смет через Runner. Тиков не выполняет."""
from pathlib import Path
import json
import sys
import subprocess

sys.path.insert(0, 'scripts')
from research_lab_presets import CITY_MAPS
from run import read, save, command, DOC

folder=Path(sys.argv[1]).resolve()/'check'
folder.mkdir(exist_ok=True)
tests=[]
for m in CITY_MAPS:
    city=read(Path(m['path']))
    layout=city['layout']
    spawns=layout['spawnCells']
    assert len({(p['x'],p['z']) for p in spawns})==len(spawns)
    info=dict(map=m['id'],limit=m['maxNpcs']+1,road=len(layout['roadCenterCells']),
        parcels=len(layout['industrialLots']),stalls=sum(p.get('isShopSite',False) for p in city['plots']),
        spawns=len(spawns),districts=len(layout['resourceDistricts']),checks=[])
    for count in (4,7,8,10,12):
        cmd=command(folder,'D',42,100,count,m['path'])
        p=subprocess.run(cmd+['--validate-only','true'],text=True,capture_output=True)
        record=dict(players=count,valid=p.returncode==0)
        if not p.returncode:
            rows=json.loads(next(l[8:] for l in p.stdout.splitlines() if l.startswith('OPENING ')))
            assert len({r['actorId'] for r in rows})==count
            record.update(distinct=len({r['industryId'] for r in rows}),
                importOnly=sum(r['decision']['distance'] is None for r in rows),
                farthest=max(r['decision']['distance'] or 0 for r in rows))
        else:
            record['error']=p.stderr.strip().splitlines()[0][:130]
        info['checks'].append(record)
        print(m['id'],record,flush=True)
    tests.append(info)
save(DOC/'data/maps.json',tests)
