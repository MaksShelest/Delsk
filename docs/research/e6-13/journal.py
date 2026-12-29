"""Влияние стратегического дневника. Передать G42.zip и пустой каталог."""
import json
from pathlib import Path
import shutil
import subprocess
import sys
import zipfile

from report import emit, save

HERE=Path(__file__).resolve().parent
OLD=HERE.parent/'e6-10'


def check(archive, root):
    live=root/'G42'
    off=root/'without'
    tables=root/'tables'
    tables.mkdir(parents=True,exist_ok=True)
    (live/'run').mkdir(parents=True)
    with zipfile.ZipFile(archive) as z:
        for name in ['motion-10000.json','run/commands.jsonl','run/events.jsonl','run/ledger.jsonl']:
            with z.open('G42/'+name) as src,(live/name).open('xb') as dest:
                shutil.copyfileobj(src,dest)
    subprocess.run([sys.executable,HERE/'run.py',off,'G','--ticks','10000','--interval','0','--journal','off'],check=True)
    subprocess.run([sys.executable,OLD/'compare.py',live,off,tables/'off.csv','--prefix','10000'],check=True)
    cost=json.loads((off/'cost.json').read_bytes())
    summary=json.loads((off/'run/summary.json').read_bytes())
    save(tables,'silent',[dict(world='without',tick=summary['tick'],state=summary['stateHash'],
                               cpu=cost['cpu'],seconds=cost['seconds'],rssKiB=cost['rssKiB'])])
    emit(tables)


if __name__=='__main__':
    check(*map(Path,sys.argv[1:]))
