"""Сверка отчёта с архивом первичных данных без запуска симуляции."""
from pathlib import Path
import subprocess
import sys
import tempfile
from evidence import DOC,DATA,sha

def main(root):
    if not __debug__:raise SystemExit('Запустите Python без -O')
    def calculate(program,*args):
        subprocess.run([sys.executable,DOC/(program+'.py'),*args],check=True)
    with tempfile.TemporaryDirectory() as work:
        dest=Path(work)/'data'
        calculate('summary',root,'--strict','--dest',dest)
        calculate('verification',root,dest)
        calculate('audit',root,dest)
        calculate('trajectory',root,dest)
        calculate('dairy',root/'previous',root/'worlds',root/'final',dest)
        calculate('boxes',DATA/'scenarios',root/'next/profiles/real-v1-15-supply.json',dest)
        calculate('stock_trial',root,dest)
        calculate('tables',dest)
        expected={f.name for f in DATA.iterdir() if f.is_file()}
        assert expected=={p.name for p in dest.iterdir()},'Различается перечень данных'
        for f in [*(Path('data')/name for name in sorted(expected)),Path('TABLES.md')]:
            assert sha(DOC/f)==sha(Path(work)/f),f
        print('Сверены все таблицы и паспорта. Файлов',len(expected)+1)

if __name__=='__main__':main(Path(sys.argv[1]).resolve())
