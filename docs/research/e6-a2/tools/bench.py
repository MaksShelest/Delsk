"""Микрозамер выбора даты на одном CPU. Вход, файловые операции и создание таблицы вынесены."""
import json
import platform
import sys
import time
import tracemalloc
from statistics import median
from pathlib import Path
from plans import cases,choose

def micro(root,out):
    s=json.loads((root/'TB/run/scenario.json').read_bytes())
    _,recipe,prices,views,cash,cost=next(cases(s))
    rows=[]
    for n in (1,4,8,16):
        sample=views[:1]*n
        def call():
            return choose(recipe,prices,sample,cash,6000,cost,False)
        expected=call()
        for _ in range(50):
            assert call()==expected
        times=[]
        for _ in range(9):
            start=time.process_time_ns()
            for _ in range(300):
                call()
            times.append(round((time.process_time_ns()-start)/300000,3))
        tracemalloc.start()
        call()
        _,peak=tracemalloc.get_traced_memory()
        tracemalloc.stop()
        rows.append(dict(periods=n,candidates=expected[-1],us=times,medianUs=median(times),peakTracedBytes=peak))
    (out/'micro.json').write_text(json.dumps(dict(python=platform.python_version(),rows=rows),indent=2)+'\n')

if __name__=='__main__':
    micro(*map(Path,sys.argv[1:]))
