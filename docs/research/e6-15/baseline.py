"""Сверка исторического H42, двух коротких V14 и чистой V17 на коммите A."""
import hashlib
import json
from pathlib import Path
import sys


def compare(history, original, current, candidate):
    old, h, m = (p/'run' for p in (original, current, candidate))
    for name in ('commands', 'events', 'ledger'):
        file = name+'.jsonl'
        rows = (old/file).read_bytes()
        with (history/'run'/file).open('rb') as source:
            assert source.read(len(rows)) == rows == (h/file).read_bytes() == (m/file).read_bytes(), name
        print(name, rows.count(b'\n'), hashlib.sha256(rows).hexdigest())
    # На границе выборов также сверяем команды голосования на самом тике 1800.
    row = json.loads((h/'commands.jsonl').read_bytes().splitlines()[588])
    assert row['submittedAtTick'] == 1073 and row['command']['action']['maximumPriceMinor'] == 550
    for name in ('scenario', 'economy-profile', 'final-state', 'physical-state', 'controllers',
                 'economy-diagnostics', 'workshops', 'fleet', 'logistics', 'development', 'market'):
        def read(p):
            return json.loads((p/(name+'.json')).read_bytes())
        a, b = read(h), read(m)
        assert a == read(old), name
        if name == 'controllers':
            for c in b:
                assert c['kind'] == 'entrepreneur-v17-stable'
                c['kind'] = 'entrepreneur-v14-city'
                state = json.loads(c['stateJson'])
                assert state['memory']['portfolio'].pop('stable') is True
                c['stateJson'] = state
            for c in a:
                c['stateJson'] = json.loads(c['stateJson'])
        elif name == 'scenario':
            for x in (a, b):
                x.pop('economyProfileId')
                x['newGame'].pop('economyProfileSha256')
        elif name == 'economy-profile':
            assert b['vNext']['activeCapabilities'].pop() == b['id'] == 'real-economy-v1-20'
            for x in (a, b):
                x.pop('id')
                x['vNext'].pop('projectionPayloadSha256')
        elif name in ('final-state', 'economy-diagnostics'):
            key = 'configHash' if name == 'final-state' else 'stateHash'
            a.pop(key)
            b.pop(key)
        assert a == b, name
    # Журнал длинного мира объединяет некоторые повторы вплоть до следующего окна.
    # Сравниваем целые записи при абсолютно одинаковой границе экспорта.
    def diary(p):
        return (p/'decision-journal.jsonl').read_bytes()
    assert diary(old) == diary(h) == diary(m).replace(b'entrepreneur-v17-stable@1', b'entrepreneur-v14-city@1')
    print('decisions', diary(old).count(b'\n'), hashlib.sha256(diary(old)).hexdigest())
    for p in (old, h, m):
        summary = json.loads((p/'summary.json').read_bytes())
        print(p.parent.name, summary['tick'], summary['stateHash'], summary['controllerStateHash'])


if __name__ == '__main__':
    compare(*map(Path, sys.argv[1:]))
