"""Отличаем успешное завершение расчёта от успешной записи контрольной точки."""
import json
from pathlib import Path
import sys
from combine import GROUPS, DATA
from measure import read, sha, write

LONG = Path('long/I-101-50000-fast')


def recovery_files(folder):
    checkpoint = folder / 'recovery.json'
    ref = read(folder / 'run/run-progress.json')['recoveryFile']
    assert sha(checkpoint) == ref['sha256']
    yield checkpoint
    yield folder / f"recovery.json.economy-t{ref['tick']}.json"
    for page in json.loads(read(checkpoint)['payloadJson']):
        source = folder / 'recovery.json.parts' / (page['sha256'] + '.gz')
        assert source.stat().st_size == page['bytes'] and sha(source) == page['sha256']
        yield source


def inventory(root):
    results = []
    for case in read(DATA / 'protocol.json'):
        if case['group'] not in GROUPS:
            continue
        key = Path(case['group']) / case['case']
        folder = root / key
        progress = read(folder / 'run/run-progress.json')
        assert progress['status'] == 'completed' and progress['failure'] is None
        assert progress['tick'] == progress['target'] == progress['lastCompletedTick']
        saved = progress['recoveryFile']
        assert saved and progress['checkpointTick'] == saved['tick'] <= progress['tick']
        fault = progress['checkpointFault'] or {}
        if fault or progress['checkpointWarning'] or progress['inspectionWarning']:
            print(key, progress['checkpointWarning'], progress['inspectionWarning'], fault)
        result = dict(group=case['group'], world=case['case'], end=progress['tick'],
                      saved=saved['tick'], remaining=progress['tick']-saved['tick'],
                      stored=progress['checkpointBytes'], sha256=saved['sha256'],
                      warning=progress['checkpointWarning'], inspectionWarning=progress['inspectionWarning'],
                      faultTick=fault.get('tick'), stage=fault.get('stage'), disabled=fault.get('disabled'),
                      observedBytes=fault.get('bytes'), limitBytes=fault.get('limitBytes'))
        if key == LONG:
            list(recovery_files(folder))
            pages = json.loads(read(folder / 'recovery.json')['payloadJson'])
            result.update(pages=len(pages), plain=sum(p['plain'] for p in pages))
        results.append(result)
    write(DATA / 'recovery.csv', results)


if __name__ == '__main__':
    inventory(Path(sys.argv[1]))
