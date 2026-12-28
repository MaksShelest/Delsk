"""Проверка восьми точек, коротких экспериментов и непрерывности воспроизведения."""
from pathlib import Path
from importlib.util import module_from_spec,spec_from_file_location
import sys
import csv


def load(folder,name):
    spec=spec_from_file_location(folder,Path(__file__).parent.parent/folder/(name+'.py'))
    mod=module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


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
        load('e6-13-1','verify').prefix(root/'M42',root/'restored')
