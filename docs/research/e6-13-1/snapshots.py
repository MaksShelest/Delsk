"""Проверка всех блоков перед ротацией очередной контрольной точки Runner."""
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import json
import zipfile

import bench

def record(source,dest,tick,a):
    index=source/'recovery.json'
    stats=source/f'recovery.json.economy-t{tick}.json'
    diary=source/f'recovery.json.decisions-t{tick}.zip'
    state=json.loads(stats.read_bytes())
    header=json.loads(index.read_bytes())
    assert header['formatVersion']==4 and state['tick']==tick
    with zipfile.ZipFile(diary) as z:
        assert json.loads(z.read('index.json'))['state']==state['stateHash']
    with zipfile.ZipFile(dest,'x',zipfile.ZIP_DEFLATED,compresslevel=2) as z:
        for path in (index,stats,source/'run/resolved-settings.json',source/'controllers.json',
                     source/'cost.json',source/'game.json'):
            z.write(path,path.name)
        if not a.electronic_practice:
            lab=json.loads(Path(__file__).with_name('lab.json').read_bytes())
            lab.update(seeds=[a.seed],ticks=a.ticks,ordinaryNpcCount=a.owners-1,
                       generations={str(i+1):'V15.1' for i in range(a.owners)},
                       marketStyles={str(i+1):'standard' for i in range(a.owners)},
                       title=f'E6.13.1 · K · {a.owners} V15.1 · seed {a.seed} · {a.ticks} тиков',
                       checkpointInterval=a.interval,decisionJournal=a.journal)
            z.writestr('lab.json',json.dumps(lab,ensure_ascii=False,indent=2)+'\n')
        z.write(diary,diary.name,compress_type=zipfile.ZIP_STORED)
        parts={p['sha256']:p['bytes'] for p in json.loads(header['payloadJson'])}
        for key,size in parts.items():
            path=source/'recovery.json.parts'/(key+'.gz')
            assert path.stat().st_size==size and bench.sha(path)==key
            z.write(path,path.relative_to(source),compress_type=zipfile.ZIP_STORED)
    with zipfile.ZipFile(dest) as z:
        assert z.testzip() is None
    print('Снимок',tick,state['stateHash'],dest,bench.sha(dest),flush=True)

def with_snapshots(a):
    target=a.out.parent/'checkpoints'
    target.mkdir(exist_ok=True,parents=True)
    source=a.out
    expected=set(range(a.interval,a.ticks,a.interval))
    def watch():
        ledger=source/'run/recovery-times.jsonl'
        while expected:
            if ledger.exists():
                for line in ledger.read_text().splitlines():
                    try:
                        tick=json.loads(line)['tick']
                    except json.JSONDecodeError:
                        continue
                    if tick in expected:
                        record(source,target/f'{source.name}-{tick}.zip',tick,a)
                        expected.remove(tick)
            if worker.done():
                worker.result()
                if expected:
                    raise RuntimeError(f'Нет снимков {sorted(expected)}')
                break
            import time
            time.sleep(3)
    with ThreadPoolExecutor(max_workers=1) as pool:
        worker=pool.submit(bench.play,a)
        watch()
        worker.result()
