"""Проверка четырёх планов через настоящий Runner. Миры в очередь не попадают."""
import sys
import tempfile
from pathlib import Path

sys.path.insert(0,'scripts')
from research_lab import Lab, read

doc=Path(__file__).resolve().parents[1]
with tempfile.TemporaryDirectory() as tmp:
    lab=Lab(Path(tmp),interactive=True)
    inputs=[]
    openings=[]
    for arm in 'ABCD':
        plan=read(doc/f'plans/{arm}.json')
        info=lab.enqueue(plan,preview_opening=True)
        assert not lab.series and not lab.thread
        assert plan.pop('generations')=={str(n):'V8' for n in range(1,11)}
        assert plan['opening']['frozen']==read(doc/'data/design.json')['roster']
        inputs.append({k:v for k,v in plan.items() if k not in ('id','title','movementSpeedMultiplier','economy')})
        assert [x['industryId'] for x in info]==plan['opening']['frozen']
        assert [x['actorId'] for x in info]==list(range(1,11))
        openings.append(info)
        print(arm,plan['economy'],plan['movementSpeedMultiplier'],len(info),plan['ticks'])
    assert all(x==inputs[0] for x in inputs) and all(x==openings[0] for x in openings)
