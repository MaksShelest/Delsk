"""Материализуем одно действительное разрешённое наблюдение из архива Runner."""
import json
from pathlib import Path
import sys
sys.path.insert(0,str(Path('scripts').resolve()))
from research_decision_archive import Archive,NAME
root=Path(sys.argv[1])/'TB/run'
with Archive(root/NAME) as archive:
    turn=json.loads(archive.line(next(archive.find(1,3700,3700))))
    assert turn['tick']==3700 and turn['actor']['value']==1
    settings=json.loads((root/'resolved-settings.json').read_bytes())['controllers']
    actor=next(c['state']['settings'] for c in settings if c['state']['settings']['actorId']==1)
    (root.parent/'snapshot.json').write_text(json.dumps(dict(observation=turn['observation'],settings=actor)))
