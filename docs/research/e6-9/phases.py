"""Стоимость фаз по счётчикам Runner и соответствие производственных линий предприятиям."""
from pathlib import Path
import sys
from compare import DOC, write
from evidence import read

KEYS=['observations','decision-barrier','policy','v2-strategy','v2-operations','v2-investment',
      'history-record','core-step','step-2','step-4','step-5','step-9','sampling-including-hash','export-decisions','invariant-ValidateLogisticsInvariants',
      'invariant-flows-and-wip','invariant-ValidateIndustryDevelopment','invariant-ValidateProductionContent']


def extract(root):
    for path in sorted((root/'evidence').glob('trial*/*/protocol.json')):
        out=path.parent
        source=root/out.parent.name/out.name/'run'
        progress=read(source/'run-progress.json')
        world=read(source/'final-state.json')
        plants=[dict(world=out.name,actor=e['ownerId']['value'],plant=e['id']['value'],line=w['id'])
            for e in world['enterprises'] for w in e.get('workshops',[])]
        if plants:write(out/'workshops.csv',plants)
        phases=progress['phases']
        stats={k:round(phases[k]['milliseconds']/1000,4) if k in phases else '' for k in KEYS}
        write(out/'phases.csv',[dict(world=out.name,**stats)])


if __name__=='__main__':extract(Path(sys.argv[1]))
