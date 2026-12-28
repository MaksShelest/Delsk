"""Мир E6.13.1. Из корня репозитория после сборки Research.Runner в Release."""
import argparse
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent/'e6-10'))
import bench

def run():
    p = argparse.ArgumentParser()
    p.add_argument('out', type=Path)
    p.add_argument('--seed', type=int, default=42)
    p.add_argument('--owners', type=int, default=11)
    p.add_argument('--ticks', type=int, default=70000)
    p.add_argument('--interval', type=int, default=10000)
    p.add_argument('--load', type=Path)
    p.add_argument('--dll', type=Path, default=Path('src/Research.Runner/bin/Release/net10.0/Research.Runner.dll'))
    p.add_argument('--revision', default=subprocess.check_output(['git', 'rev-parse', 'HEAD'], text=True).strip())
    p.add_argument('--journal', choices=['strategic', 'off'], default='strategic')
    p.add_argument('--save-all',action='store_true',help='Хранить точки до ротации Runner')
    p.add_argument('--electronic-practice', action='store_true', help='Отдельная проверка баланса вне основного сравнения')
    a = p.parse_args()
    a.profile, a.policy = 'real-v1-18', 'V15.1'
    a.city = dict.fromkeys(('migration','extraShelf','flexibleRotation','startingCart'),True)
    if a.electronic_practice:
        if a.load:
            p.error('Контрольная точка использует собственные правила')
        a.city['electronicPractice']=True
    a.mode, a.legacy, a.stage = 'fast', False, None
    a.extra = ['--decision-journal', a.journal]
    if a.save_all:
        if a.load or a.interval<=0:
            p.error("Для сохранения всех точек нужен новый мир и положительный интервал")
        from snapshots import with_snapshots
        with_snapshots(a)
    else:
        bench.play(a)


if __name__ == '__main__':
    run()
