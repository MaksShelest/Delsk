#!/usr/bin/env bash
# Контроль V6 по командам попытки tools/live.py на тысячу тиков.
set -eu
roots=("$1"/pause/*/runs/*/1)
[ "${#roots[@]}" = 1 ]
base="${roots[0]}"
out="$1/replay"
dotnet src/Research.Runner/bin/Release/net10.0/Research.Runner.dll --scenario "$base/scenario.json" \
    --replay "$base/commands.jsonl" --research-modifications "$base/research-modifications.json" \
    --output "$out" --ticks 1000
for name in commands ledger events; do
    cmp "$base/$name.jsonl" "$out/$name.jsonl"
done
python3 - "$base" "$out" <<'PY'
from pathlib import Path
import json
import sys
a,b=[json.loads((Path(arg)/'summary.json').read_bytes()) for arg in sys.argv[1:]]
assert a['stateHash']==b['stateHash'] and a['tick']==b['tick']==1000
print(a['stateHash'])
PY
