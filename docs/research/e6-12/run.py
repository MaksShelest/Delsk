"""Матрица E6.12. Из корня репозитория после сборки Research.Runner в Release."""
import argparse
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent/'e6-10'))
import bench

# Миграция, полки, ротация, тележка. X — четвёртая точка факторного плана.
MATRIX = dict(A='0000', B='1000', C='0100', X='1100', D='0110',
              E='0110', F='0001', G='0000', H='1111', J='1111', K='0111')


def strategy(variant):
    return 'H' if variant=='K' else variant


def settings(variant):
    profile = 'real-v1-17' if variant == 'A' else 'real-v1-18'
    policy = 'V14' if strategy(variant) in 'EFGH' else 'V13'
    controls = dict(zip(('migration', 'extraShelf', 'flexibleRotation', 'startingCart'),
                        (x == '1' for x in MATRIX[variant])))
    return profile, policy, controls


def run():
    p = argparse.ArgumentParser()
    p.add_argument('out', type=Path)
    p.add_argument('variant', choices=MATRIX)
    p.add_argument('--seed', type=int, default=42)
    p.add_argument('--owners', type=int, default=11)
    p.add_argument('--ticks', type=int, default=70000)
    p.add_argument('--interval', type=int, default=10000)
    p.add_argument('--load', type=Path)
    p.add_argument('--dll', type=Path, default=Path('src/Research.Runner/bin/Release/net10.0/Research.Runner.dll'))
    p.add_argument('--revision', default=subprocess.check_output(['git', 'rev-parse', 'HEAD'], text=True).strip())
    p.add_argument('--journal', choices=['strategic', 'off'], default='strategic')
    a = p.parse_args()
    a.profile, a.policy, a.city = settings(a.variant)
    a.mode, a.legacy, a.stage = 'fast', False, None
    a.extra = ['--decision-journal', a.journal]
    a.variant=strategy(a.variant)
    bench.play(a)


if __name__ == '__main__':
    run()
