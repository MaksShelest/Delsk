#!/usr/bin/env python3
"""Compare continuous/loaded evidence, excluding wall-clock timings. Author: Шелестов Максим Евгеньевич."""
import gzip
from pathlib import Path
import sys


def open_decisions(path):
    if path.exists():
        return path.open('rb')
    return gzip.open(path.with_suffix('.jsonl.gz'), 'rb')


def same_decisions(original, loaded):
    with open_decisions(original) as left, open_decisions(loaded) as right:
        while True:
            block = left.read(1 << 20)
            if block != right.read(1 << 20):
                return False
            if not block:
                return True


world_only='--world-only' in sys.argv
if world_only: sys.argv.remove('--world-only')
if len(sys.argv) < 3 or len(sys.argv[1:]) % 2:
    raise SystemExit('Usage: verify_checkpoint_exports.py CONTINUOUS LOADED [CONTINUOUS LOADED]')
for original, loaded in zip(sys.argv[1::2], sys.argv[2::2]):
    names=['development.json', 'workshops.json', 'demolition.json', 'final-state.json', 'ledger.jsonl', 'events.jsonl', 'commands.jsonl', 'metrics.csv', 'labor.csv', 'controllers.json', 'decisions.jsonl', 'agents.csv', 'market.json', 'scenario.json', 'delivery.json', 'logistics.json', 'capital-demand.json', 'elections.json', 'support.json', 'public-events.jsonl', 'model-decisions.jsonl', 'public-economy.json', 'research-modifications.json', 'physical-state.json', 'negotiations.json']
    if (Path(original)/'production-content.json').exists() or (Path(loaded)/'production-content.json').exists(): names.append('production-content.json')
    if (Path(original)/'fleet.json').exists() or (Path(loaded)/'fleet.json').exists(): names.append('fleet.json')
    if (Path(original)/'roads.json').exists() or (Path(loaded)/'roads.json').exists(): names.append('roads.json')
    if (Path(original)/'billing.json').exists() or (Path(loaded)/'billing.json').exists(): names.append('billing.json')
    if (Path(original)/'services.json').exists() or (Path(loaded)/'services.json').exists(): names.append('services.json')
    for name in names:
        if world_only and name in ['controllers.json','decisions.jsonl','agents.csv','model-decisions.jsonl']: continue
        left, right = Path(original)/name, Path(loaded)/name
        matches = same_decisions(left, right) if name == 'decisions.jsonl' else left.read_bytes() == right.read_bytes()
        if not matches:
            raise SystemExit(f'Continuation mismatch: {original} vs {loaded}: {name}')
    print(f'{original} == {loaded}: states, all tick hashes, flows, events and commands match')
