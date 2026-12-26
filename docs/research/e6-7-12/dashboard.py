"""Автономный просмотр основных таблиц. Внешние библиотеки и сервер не требуются."""
from pathlib import Path
import csv
import json
import sys
from evidence import DATA

def render(path):
    def read(name):
        with (DATA/(name+'.csv')).open(encoding='utf-8') as f:return list(csv.DictReader(f))
    data={name:read(name) for name in ('means','industries','actions','trajectory','worlds')}
    page=Path(__file__).with_name('report.html.in').read_text(encoding='utf-8')
    path.write_text(page.replace('/*DATA*/null',json.dumps(data,ensure_ascii=False).replace('<',r'\u003c')),encoding='utf-8')

if __name__=='__main__':render(Path(sys.argv[1]))
