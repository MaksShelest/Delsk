"""Только разрешение настроек и --validate-only. Задания в очередь не добавляются."""
from pathlib import Path
import sys
import tempfile

sys.path.insert(0, 'scripts')
from research_lab import Lab, expand
from run import DOC, read

roster = read(DOC/'data/final/runs.json')['B42']['roster']
with tempfile.TemporaryDirectory() as folder:
    lab = Lab(Path(folder), interactive=True)
    for name, generation in [('V4', 'V2R6311'), ('V5', 'V5')]:
        plan = read(DOC/'plans'/(name+'.json'))
        assert plan['ticks']==60000 and plan['seeds']==[42] and plan['repetitions']==1
        arm, = expand(plan, lab.workspace)[2]
        assert arm['economy']['npc']['cashReserveMinor']==6000
        assert arm['controllers']['generations']=={str(i):generation for i in range(1,11)}
        people = lab.enqueue(plan, preview_opening=True)
        assert [p['industryId'] for p in people]==roster and not lab.series
        print(name, len(people), 'игроков, состав совпадает с B42')
