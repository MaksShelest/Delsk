"""Проверка настоящего архива одной попытки без повторного запуска симуляции."""
from pathlib import Path
import json
import shutil
import sys
import tempfile
import time
import zipfile

DOC=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(DOC.parents[2]/'scripts'))
from research_analysis import Snapshot,economic_package


def verify(attempt,plan_path):
    with tempfile.TemporaryDirectory() as work:
        root=Path(work)
        shutil.copytree(attempt,root/'runs/j/1')
        (root/'inputs').mkdir()
        settings=json.loads((attempt/'resolved-settings.json').read_bytes())
        plan=json.loads(plan_path.read_bytes())
        mode=settings.get('researchMode','scientific')
        assert plan['economy']==settings['economy']['id'] and plan.get('researchMode','scientific')==mode
        job=dict(id='j',attempt=1,status='succeeded',arm='arm-0',ticks=settings['horizon'],seed=settings['seed'],
                 recording='normal',mode='algorithmic',researchMode=mode)
        plan.update(ticks=job['ticks'],seeds=[job['seed']])
        snap=Snapshot(root,dict(id='check',plan=plan,job=job),1)
        tmp=root/'test.zip'
        start=time.monotonic()
        with tmp.open('wb') as stream:
            economic_package(snap,stream)
        elapsed=time.monotonic()-start
        with zipfile.ZipFile(tmp) as z:
            assert not z.testzip() and len(z.namelist())==len(set(z.namelist()))
            m=json.loads(z.read('manifest.json'))
            assert not m['incomplete'],str(json.loads(z.read('diagnostics.json'))['issues'])[:320]
            data=json.loads(z.read('city-economy.json'))
            assert data['flows']['error']==0 and len(data['businesses'])==10
            if 'consumerMarket' in data:
                audit=data['audit']
                assert audit['exchange']['turnover']==data['flows']['npcTurnover']
                assert len({c['recipe'] for c in audit['chains']})==len(settings['economy']['world']['recipes'])
                assert sum(c['units'] for c in audit['chains'])==sum(p['outputUnits'] for p in data['businesses'])
                assert {'consumer-market.csv','production-chains.csv','b2b-summary.csv'}<=set(z.namelist())
                if plan['economy']=='real-economy-v1-14':
                    assert {'consumer-orders.csv','market-decisions.csv','market-opportunities.csv'}<=set(z.namelist())
                    assert sum(row['pending'] for row in audit['orders'])==sum(row['pending'] for row in data['consumerMarket'])
            return dict(run=attempt.parent.name,seconds=round(elapsed,3),bytes=tmp.stat().st_size,
                        files=len(z.namelist()),incomplete=m['incomplete'])


if __name__=='__main__':
    print(json.dumps(verify(Path(sys.argv[1]),Path(sys.argv[2]))))
