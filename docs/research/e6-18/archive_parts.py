"""Две автономные выборки решений из фиксированного экспорта City E6.18.1."""
import argparse
from array import array
from bisect import bisect_right
from contextlib import ExitStack
import csv
import hashlib
import json
from pathlib import Path
import zipfile

from archive_check import (HERE, MARKER, NAME, Archive, MetadataStream, pages,
                           read, records, reindex, sha, verify_archive, verify_index, write)

EXPECTED = 'ff55ee6db667b64ae06309d8465029799faf83e2c322f0343da664664a2cee0f'
BOUNDARY = 90_000


def source_info(source):
    with (HERE/'data/archive-slots.csv').open(encoding='utf-8-sig', newline='') as f:
        row, = (r for r in csv.DictReader(f) if r['world'] == 'cityLong42')
    marker = json.loads((source/MARKER).read_bytes())
    closed = json.loads((source/'export-complete.json').read_bytes())
    if marker['archiveSha256'] != EXPECTED or row['sha256'] != EXPECTED:
        raise ValueError('Нужен исходный экспорт cityLong42 из таблицы archive-slots.csv')
    assert closed['complete'] is True and closed['controllerHistory'] == NAME
    assert closed['tick'] == int(row['end']) == 100_000
    assert closed['controllerDecisionTurns'] == marker['turns'] == int(row['turns'])
    return marker, row


def reachability(src, index, split):
    # Биты 1 и 2 показывают принадлежность узла первой и второй выборке.
    # Дочерние номера строго меньше родительского. Достаточно одного
    # обратного прохода независимо от глубины и числа общих поддеревьев.
    flags = bytearray(index['nodes'])
    rows = index['rows']
    for pos, turn in enumerate(records(src, 'turns', len(rows), 128)):
        meta = json.loads(turn['metadata'])
        assert [meta['tick'], meta['actor']['value']] == rows[pos]
        assert turn['metadata'].count('"observation":null') == 1
        assert len(turn['roots']) == len(index['fields'])
        bit = 1 if pos < split else 2
        for root in turn['roots']:
            assert type(root) is int and -1 <= root < len(flags)
            if root != -1:
                flags[root] |= bit
    holes = 0
    for number in reversed(pages(len(flags), 2048)):
        page = read(src, f'nodes/{number}')
        assert len(page) == min(2048, len(flags)-number*2048)
        for offset in range(len(page)-1, -1, -1):
            ident = number*2048 + offset
            mask, node = flags[ident], page[offset]
            if node is None:
                assert mask == 0, ('Ссылка на пропуск', ident)
                holes += 1
                continue
            assert mask, ('Недостижимый узел', ident)
            assert node['kind'] in range(4)
            if node['kind'] == 0:
                assert isinstance(node['json'], str)
                continue
            if node['kind'] == 1:
                shape = node.get('shape', 0)
                assert 0 <= shape < len(index['shapes'])
                assert len(node['children']) == len(index['shapes'][shape])
            for child in node['children']:
                assert type(child) is int and 0 <= child < ident
                flags[child] |= mask
    assert holes == flags.count(0)
    return flags


def remap(item, key, table):
    # Общие узлы могут получить разные номера в двух выборках.
    if key not in item:
        return item
    refs = item[key].copy()
    reindex(refs, table, key == 'roots')
    return item | {key: refs}


class Part:
    def __init__(self, path, index, flags, bit, start, stop):
        self.path, self.bit, self.start = path, bit, start
        self.back = array('i', (i for i, mask in enumerate(flags) if mask & bit))
        assert 0 < len(self.back) <= 8_000_000
        self.ids = array('i', [-1]) * len(flags)
        for new, old in enumerate(self.back):
            self.ids[old] = new
        self.index = index | dict(nodes=len(self.back), rows=index['rows'][start:stop])
        self.chunk = []
        self.metadata = hashlib.sha256()

    def append(self, z, key, size, pos, item):
        self.chunk.append(item)
        length = len(self.back) if key == 'nodes' else len(self.index['rows'])
        if len(self.chunk) == size or pos+1 == length:
            write(z, f'{key}/{pos//size}', self.chunk)
            self.chunk.clear()


def create(src, index, parts):
    with ExitStack() as stack:
        outputs = []
        for part in parts:
            part.path.parent.mkdir()
            z = stack.enter_context(zipfile.ZipFile(part.path, 'x'))
            write(z, 'index.json', part.index)
            outputs.append((part, z))
        for i, node in enumerate(records(src, 'nodes', index['nodes'], 2048)):
            for part, z in outputs:
                new = part.ids[i]
                if new != -1:
                    part.append(z, 'nodes', 2048, new, remap(node, 'children', part.ids))
        for i, turn in enumerate(records(src, 'turns', len(index['rows']), 128)):
            part, z = outputs[int(i >= parts[1].start)]
            part.append(z, 'turns', 128, i-part.start, remap(turn, 'roots', part.ids))
        assert not any(part.chunk for part in parts)


def reverse_check(src, index, parts, flags):
    # Полная сверка по обратной нумерации. Общий узел проверяется дважды.
    with ExitStack() as stack:
        copies = []
        for part in parts:
            z = stack.enter_context(zipfile.ZipFile(part.path))
            assert read(z, 'index.json') == part.index
            copies.append((part, enumerate(records(z, 'nodes', len(part.back), 2048)),
                           records(z, 'turns', len(part.index['rows']), 128)))
        for i, node in enumerate(records(src, 'nodes', index['nodes'], 2048)):
            for part, nodes, _ in copies:
                if flags[i] & part.bit:
                    pos, rebuilt = next(nodes)
                    assert part.back[pos] == i
                    assert remap(rebuilt, 'children', part.back) == node
        for i, turn in enumerate(records(src, 'turns', len(index['rows']), 128)):
            part, _, turns = copies[int(i >= parts[1].start)]
            assert remap(next(turns), 'roots', part.back) == turn
            part.metadata.update((turn['metadata'] + index['newline']).encode())
        for _, nodes, turns in copies:
            assert next(nodes, None) is None and next(turns, None) is None


def verify_part(part, marker):
    path, rows = part.path, part.index['rows']
    storage = marker | dict(archiveSha256=sha(path), compressedBytes=path.stat().st_size,
                            turns=len(rows))
    path.with_name(MARKER).write_text(json.dumps(storage)+'\n', encoding='utf-8')
    # Только параметры сверки поднабора. Маркер завершения мира не создаётся.
    with path.open('rb') as f:
        verify_index(f, storage, dict(controllerHistory=NAME, controllerDecisionTurns=len(rows)))
    probes = []
    with Archive(path) as archive:
        assert archive.rows == rows
        for actor in range(1, 12):
            cursors = list(archive.find(actor))
            for cursor in (cursors[0], cursors[-1]):
                line = archive.line(cursor)
                entry = json.loads(line)
                assert [entry['tick'], entry['actor']['value']] == rows[cursor]
                assert entry['observation']
                probes.append(dict(actor=actor, tick=entry['tick'], cursor=cursor,
                                   sha256=hashlib.sha256(line).hexdigest()))
    digest = hashlib.sha256()
    with MetadataStream(path) as stream:
        stream.seek(0)
        for i in range(len(rows)):
            assert stream.tell() == i
            digest.update(stream.readline())
        assert not stream.readline() and digest.digest() == part.metadata.digest()
    with MetadataStream(path, actor=7, detail=True) as stream:
        stream.seek(next(p['cursor'] for p in probes if p['actor'] == 7))
        assert json.loads(stream.readline())['actor']['value'] == 7
        try:
            stream.seek(next(p['cursor'] for p in probes if p['actor'] == 8))
        except ValueError:
            pass
        else:
            raise AssertionError('Прочитано чужое решение')
    return dict(directory=path.parent.name, firstTick=rows[0][0], lastTick=rows[-1][0],
                sourceOffset=part.start, nodes=len(part.back), turns=len(rows),
                compressedBytes=storage['compressedBytes'], sha256=storage['archiveSha256'],
                metadataSha256=digest.hexdigest(), probes=probes)


def verify(source, output):
    if not __debug__:
        raise RuntimeError('Проверки требуют Python без -O')
    if output.resolve().is_relative_to(source.resolve()) or output.exists():
        raise ValueError('Нужен новый каталог вне исходного экспорта')
    marker, row = source_info(source)
    with (source/NAME).open('rb') as f:
        verify_archive(f, marker)
        with zipfile.ZipFile(f) as src:
            index = read(src, 'index.json')
            assert index['version'] == 1 and index['nodes'] == int(row['slots'])
            assert index['nodePage'] == 2048 and index['turnPage'] == 128
            rows = index['rows']
            assert len(rows) == marker['turns']
            assert len(src.infolist()) == 1+len(pages(index['nodes'], 2048))+len(pages(len(rows), 128))
            assert all(a[0] <= b[0] for a, b in zip(rows, rows[1:]))
            split = bisect_right(rows, BOUNDARY, key=lambda x: x[0])
            assert 0 < split < len(rows)
            flags = reachability(src, index, split)
            holes, common = flags.count(0), flags.count(3)
            assert holes == int(row['holes']) and len(flags)-holes == int(row['nodes'])
            parts = (Part(output/'early'/NAME, index, flags, 1, 0, split),
                     Part(output/'late'/NAME, index, flags, 2, split, len(rows)))
            assert sum(len(p.back) for p in parts) == len(flags)-holes+common
            print('Достижимых узлов', *(len(p.back) for p in parts), 'общих', common, flush=True)
            output.mkdir(parents=True)
            create(src, index, parts)
            print('Записаны обе выборки', flush=True)
            reverse_check(src, index, parts, flags)
    print('Восстановлены исходные узлы и ходы', flush=True)
    result = dict(world=row['world'], source=marker, boundaryInclusive=BOUNDARY,
                  slots=len(flags), holes=holes, checkedNodes=len(flags)-holes,
                  sharedNodes=common, checkedTurns=len(rows),
                  parts=[verify_part(part, marker) for part in parts])
    assert sum(p['turns'] for p in result['parts']) == len(rows)
    (output/'archive-parts.json').write_text(json.dumps(result, indent=2)+'\n', encoding='utf-8')
    print('Обе выборки проверены штатными читателями')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path)
    parser.add_argument('out', type=Path)
    args = parser.parse_args()
    verify(args.source, args.out)
