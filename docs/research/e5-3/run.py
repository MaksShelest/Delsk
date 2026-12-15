"""Reproduce E5.3 from repository root with a built Release Runner. No network calls."""
import argparse
import concurrent.futures
import json
from pathlib import Path
import subprocess
import time

MAPS = dict(A="compact-valley-i6c8c", B="compact-valley-i6c8c", C="long-tract-v1", D="long-tract-v2")
# Seed 42 and 137 use the natural v1 roster in the matched v2 runs.
MATCH = {42: "woodworking,materials,food", 137: "food,woodworking,woodworking"}
PLAN = [
    "A42-3-17000", "D42-3-10000m", "D42-3-10000", "D42-3-30000", "B42-3-30000s", "C42-3-10000",
    "B42-3-10000", "D43-3-10000", "D44-3-10000", "D45-3-10000", "D46-3-10000",
    "C137-3-20000", "D137-3-20000m", "B137-3-30000", "D137-3-10000",
    "D271-3-10000", "D809-3-10000", "D43-6-1000", "D44-10-1000",
    "D45-3-1000s", "D46-6-1000s", "D42-3-10000s",
]


def run(args, key):
    arm, suffix = key[0], key[-1] if key[-1] in 'ms' else ''
    seed, count, ticks = map(int, key[1:].removesuffix(suffix).split('-'))
    output = args.out / (key + '.json')
    policy = "strategic" if suffix == 's' else 'ordinary'
    if suffix == 'm':
        policy += '@' + MATCH[seed]
    profile = 'i6c8d' if arm == 'A' else 'real-v1-1'
    cmd = ["dotnet", args.dll, "--study-e53", f"scenarios/vnext/{MAPS[arm]}.json",
           args.profiles / (profile + '.json'), seed, count, ticks, policy, 'detail', output]
    if arm == 'A':
        cmd.append(1000)
    if output.exists():
        raise FileExistsError(output)
    with output.with_suffix('.log').open('x') as log:
        print(' '.join(map(str, cmd)), file=log, flush=True)
        started = time.monotonic()
        result = subprocess.run(list(map(str, cmd)), stdout=log, stderr=subprocess.STDOUT, check=False)
        print(f'exit={result.returncode} total={time.monotonic()-started:.3f}', file=log)
    if result.returncode:
        print(key, 'error, inspect log', flush=True)
        return False
    data = json.loads(output.read_text())
    waits = [s for s in data['movement']['objects'] if s['longWait'] or s['warning']]
    print(key, data['ms'], 'ms', data['peakMiB'], 'MiB',
          [(s['id'], s['maxWait'], s['worstReason']) for s in waits],
          [a['metrics'].get('last.ProductionCompleted') for a in data['actors'].values()], flush=True)
    return True


if __name__ == '__main__':
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--dll', type=Path, default=Path('src/Research.Runner/bin/Release/net10.0/Research.Runner.dll'))
    p.add_argument('--profiles', type=Path, required=True)
    p.add_argument('--out', type=Path, required=True)
    p.add_argument('--jobs', type=int, default=2)
    p.add_argument('runs', nargs='*')
    opts = p.parse_args()
    opts.out.mkdir(exist_ok=True, parents=True)
    with concurrent.futures.ThreadPoolExecutor(opts.jobs) as pool:
        results = list(pool.map(lambda key: run(opts, key), opts.runs or PLAN))
    raise SystemExit(0 if all(results) else 1)
