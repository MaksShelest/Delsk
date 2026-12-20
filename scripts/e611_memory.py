"""Дискретные измерения Linux cgroup v2 вне процесса Runner. Запускать до старта мира."""
import argparse
import json
from pathlib import Path
import time


def observe(folder):
    last = 0
    file = folder/'run/run-progress.json'
    while True:
        try:
            progress = json.loads(file.read_bytes())
            if progress['tick']//1000 > last:
                groups = Path('/sys/fs/cgroup/memory.stat').read_text().splitlines()
                disk = sum(f.stat().st_size for f in folder.rglob('*') if f.is_file())
                row = dict(tick=progress['tick'], active=progress['simulationSeconds'],
                           working=progress.get('workingSetBytes'),peak=progress.get('peakWorkingSetBytes'),
                           gc=progress['gc'],checkpoint=progress['checkpointTick'],bytes=progress.get('checkpointBytes'),
                           diskBytes=disk,cgroup={k:int(v) for k,v in (line.split() for line in groups)
                                                  if k in ('anon','file')})
                print(json.dumps(row),flush=True)
                last = progress['tick']//1000
            if progress['status'] in ('completed','cancelled','failed','timeout','interrupted'):
                break
        except (json.JSONDecodeError, FileNotFoundError):
            pass
        time.sleep(2)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder',type=Path)
    observe(parser.parse_args().folder)
