"""Длинные планы только проверяются. Серии не создаются."""
import sys
import tempfile
from pathlib import Path
from study import DOC, run

sys.path.insert(0,'scripts')
from research_lab import Lab, expand

plans = [run.read(DOC/'plans'/p) for p in ('1.10.json','1.11.json')]
assert {k for k in plans[0] if plans[0][k]!=plans[1][k]}=={'economy','id','title'}
with tempfile.TemporaryDirectory() as work:
    lab = Lab(Path(work),interactive=True)
    for p in plans:
        assert p['ticks']==60000 and p['seeds']==[42] and p['repetitions']==1
        arm, = expand(p,lab.workspace)[2]
        assert arm['economy']['npc']['cashReserveMinor']==6000
        assert arm['economy']['npc']['decisionIntervalTicks']==5
        assert arm['controllers']['generations']=={str(i):'V5' for i in range(1,11)}
        preview = lab.enqueue(p,preview_opening=True)
        assert not lab.series and [x['industryId'] for x in preview]==p['opening']['frozen']
        print(p['economy'],len(preview),'назначений, очередь пуста')
