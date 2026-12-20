"""Матрица E6.A2. Запускать из корня репозитория в чистом каталоге."""
import os
import sys
from pathlib import Path
import argparse

sys.path.insert(0,str(Path('scripts').resolve()))
import e63_run

BASE = 'ea64b3d4f90f5dac90a19c6a50a03c1d16bcf0b6'
DLL = Path('src/Research.Runner/bin/Release/net10.0/Research.Runner.dll')
SETS = {'T': (42,7), 'U': (100,6), 'H': (3187,7)}
POLICIES = {'A':'V1','B':'V2','D':'V2','K':'V2','F':'V2'}
RUNS = {p+k:(seed,n,g,6000) for p,(seed,n) in SETS.items() for k,g in POLICIES.items()}

if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('root',type=Path)
    parser.add_argument('runs',choices=RUNS,nargs='+')
    args=parser.parse_args()
    for key in args.runs:
        mode = key[-1]
        probe = mode in ('D','K','F')
        assembly = args.root/'copy'/DLL if probe else DLL
        if not assembly.is_file():
            raise SystemExit(f'Нет сборки {assembly}')
        os.environ['E6A2_MODE']=mode
        revision=BASE+('+'+mode if probe else '')
        e63_run.run(args.root,key,assembly,revision,RUNS[key])
