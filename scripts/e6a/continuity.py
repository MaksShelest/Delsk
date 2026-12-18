"""Серия K. Проверка записи, нагрузки, параллельных миров, снимка и повтора команд."""
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import time
from worlds import RUNNER

def compare(root):
    folder = root / 'K'
    folder.mkdir(exist_ok=False)
    save = folder / 't400.save'
    setup = ['--script', 'baseline', '--scenario', 'scenarios/vnext/long-tract-v3.json',
             '--economy', str(root/'profiles/real-v1-8.json'), '--new-game', str(root/'M2/game.json')]
    elections = '--research-human algorithmic --research-continue-after-victory true --research-ballot self'.split()
    diag = '--economy-diagnostics true --economy-sample true --progress true --host-profile true'.split()
    def once(name, args):
        dest = folder/name
        cmd = ['dotnet', RUNNER, '--ticks','800','--output',str(dest),
               '--compress-controller-turns','true',*args]
        start = time.monotonic()
        with (folder/(name+'.log')).open('w') as log:
            subprocess.run(cmd, check=True, stdout=log, stderr=subprocess.STDOUT)
        elapsed = time.monotonic()-start
        summary = json.loads((dest/'summary.json').read_text())
        if summary['status']!='succeeded' or summary['tick']!=800:
            raise RuntimeError(name)
        row = dict(id=name, ticks=400 if name=='load' else 800, seconds=round(elapsed,3),
                   world=summary['stateHash'], controllers=summary['controllerStateHash'])
        if name=='save':
            row.update(bytes=save.stat().st_size, checkpointSeconds=json.loads((dest/'run-progress.json').read_text())['checkpointSeconds'])
        if '--economy-diagnostics' in args:
            row.update(diagnostics=hashlib.sha256((dest/'economy-diagnostics.json').read_bytes()).hexdigest())
        print(name, elapsed, row['world'][:12],flush=True)
        return row
    rows = [once('single',setup+elections)]
    with ThreadPoolExecutor(2) as pool:
        a = pool.submit(once,'parallel',setup+elections)
        b = pool.submit(once,'measured',setup+elections+diag)
        rows.extend([a.result(),b.result()])
    rows.append(once('save', setup+elections+diag+['--checkpoint',str(save),'--checkpoint-at','400']))
    rows.append(once('load', ['--load',str(save)]+elections+diag))
    base = folder/'single'
    rows.append(once('replay',['--scenario',str(base/'scenario.json'),'--replay',str(base/'commands.jsonl'),
                                '--research-modifications',str(base/'research-modifications.json')]))
    (folder/'continuity.json').write_text(json.dumps(rows,indent=2)+'\n')
    assert len({r['world'] for r in rows})==1
    assert len({r['controllers'] for r in rows[:-1]})==1
if __name__ == '__main__':
    compare(Path(sys.argv[1]))
