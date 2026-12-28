"""Проверка восьми точек, коротких экспериментов и непрерывности воспроизведения."""
from pathlib import Path
from importlib.util import module_from_spec,spec_from_file_location
import sys
import csv
import json


def load(folder,name):
    spec=spec_from_file_location(folder,Path(__file__).parent.parent/folder/(name+'.py'))
    mod=module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def compare_runs(root):
    build=None
    for name in ('M42','M100','M101','restored','conservative'):
        folder=root/name
        if name=='conservative' and not folder.exists():
            continue
        def read(file):
            return json.loads((folder/file).read_bytes())
        cost=read('cost.json')
        assert cost['exit']==0
        if build is None:
            build=cost['dlls']
        assert cost['dlls']==build
        summary=read('run/summary.json')
        diary=read('run/decision-journal.meta.json')
        assert summary['status']=='succeeded' and diary['mode']=='strategic'
        assert diary['through']==summary['tick'] and diary['from']==0
        assert diary['controllers']=={str(i):'entrepreneur-v17-stable@1' for i in range(1,12)}
        assert read('run/scenario.json')['economyProfileId']=='real-economy-v1-20'
        with (folder/'run/decision-journal.jsonl').open('rb') as f:
            n=sum(1 for line in f)
        assert n>0
        print(name,summary['tick'],n,summary['stateHash'],summary['controllerStateHash'])
    for name in ('restored','conservative'):
        if (root/name).exists():
            assert (root/'M42/run/scenario.json').read_bytes()==(root/name/'run/scenario.json').read_bytes()
            print(name)
            load('e6-13-1','verify').prefix(root/'M42',root/name)


if __name__=='__main__':
    root=Path(sys.argv[1])
    if root.name=='cases':
        rows=list(load('e6-14','prepared').tables(root,'stable-',2))
        with (Path(__file__).parent/'data/prepared.csv').open('w',newline='') as f:
            writer=csv.DictWriter(f,fieldnames=list(dict.fromkeys(k for row in rows for k in row)),lineterminator='\n')
            writer.writeheader()
            writer.writerows(rows)
    else:
        load('e6-14','verify').check(root/'checkpoints','M','V17')
        compare_runs(root)
