"""Индекс Normal. На диске только версии доступных контроллеру полей, без обращения к текущему миру."""
import argparse
from collections import OrderedDict
import gzip
import hashlib
import json
from pathlib import Path
import zipfile

NAME = 'decisions.dag.zip'
MIB = 1024**2
LIMIT = 64 * MIB


def quoted(name):
    # Имена полей DTO и ключи справочников в стандартной кодировке Utf8JsonWriter.
    text = json.dumps(name, ensure_ascii=True)
    for symbol in "<>&'+`":
        text = text.replace(symbol, f'\\u{ord(symbol):04X}')
    return text.encode()


class Archive:
    def __init__(self, path):
        self.path = path
        self.cache = OrderedDict()
        self.pages = OrderedDict()
        self.cached = 0

    def __enter__(self):
        if self.path.is_symlink() or self.path.stat().st_size > 1024*MIB:
            raise ValueError('Некорректный архив решений')
        self.file = zipfile.ZipFile(self.path)
        try:
            self.index = self._read('index.json')
            index = self.index
            if (index['version'] != 1 or index['nodePage'] != 2048 or index['turnPage'] != 128
                    or not 0 <= index['nodes'] <= 8_000_000 or index['newline'] not in ('\n','\r\n')
                    or len(index['rows']) > 2_000_000):
                raise ValueError('Неизвестный формат индекса')
            self.rows = index['rows']
            self.fields = [quoted(k) + b':' for k in index['fields']]
            self.shapes = [[quoted(k) + b':' for k in names] for names in index['shapes']]
            return self
        except BaseException:
            self.file.close()
            raise

    def __exit__(self, *_):
        self.file.close()
        self.pages.clear()
        self.cache.clear()
        self.cached = 0

    def _read(self, name):
        if self.file.getinfo(name).file_size > LIMIT:
            raise ValueError('Превышен размер страницы истории')
        return json.loads(self.file.read(name))

    def _entry(self, table, ident):
        size = self.index['turnPage' if table == 'turns' else 'nodePage']
        name = f'{table}/{ident//size}'
        if name not in self.pages:
            self.pages[name] = self._read(name)
            if len(self.pages) > 24:
                self.pages.popitem(last=False)
        self.pages.move_to_end(name)
        return self.pages[name][ident % size]

    def _render(self, ident, depth=0):
        if not 0 <= ident < self.index['nodes'] or depth > 128:
            raise ValueError('Неверная ссылка в наблюдении')
        if ident in self.cache:
            self.cache.move_to_end(ident)
            return self.cache[ident]
        node = self._entry('nodes', ident)
        kind = node['kind']
        if kind == 0:
            raw = node['json'].encode()
        elif kind in (1, 2, 3):
            values = []
            size = 2
            keys = self.shapes[node.get('shape', 0)] if kind == 1 else None
            if keys is not None and len(keys) != len(node['children']):
                raise ValueError('Не совпадает схема поля')
            for i, child in enumerate(node['children']):
                if child >= ident:
                    raise ValueError('Ссылка на будущую версию')
                part = self._render(child, depth + 1)
                if kind == 1:
                    part = keys[i] + part
                if kind == 3:
                    if not part.startswith(b'['):
                        raise ValueError('Неверный сегмент массива')
                    part = part[1:-1]
                size += len(part) + 1
                if size > LIMIT:
                    raise ValueError('Превышен размер наблюдения')
                values.append(part)
            raw = (b'{' if kind == 1 else b'[') + b','.join(values) + (b'}' if kind == 1 else b']')
        else:
            raise ValueError('Неизвестный тип узла')
        self.cache[ident] = raw
        self.cached += len(raw)
        while self.cached > LIMIT or len(self.cache) > 100_000:
            self.cached -= len(self.cache.popitem(last=False)[1])
        return raw

    def find(self, actor=None, first=0, last=1_000_000, cursor=0):
        for i in range(cursor, len(self.rows)):
            tick, who = self.rows[i]
            if first <= tick <= last and (actor is None or actor == who):
                yield i

    def line(self, i, observation=True):
        if not 0 <= i < len(self.rows):
            raise ValueError('Запись решения отсутствует')
        entry = self._entry('turns', i)
        meta = entry['metadata'].encode()
        row = json.loads(meta)
        if [row['tick'],row['actor']['value']] != self.rows[i] or len(self.fields) != len(entry['roots']):
            raise ValueError('Индекс решения не совпадает с записью')
        if observation:
            parts = []
            size = len(meta)
            for name, root in zip(self.fields,entry['roots']):
                if root != -1:
                    value = self._render(root)
                    size += len(name) + len(value) + 1
                    if size > LIMIT:
                        raise ValueError('Превышен размер решения')
                    parts.append(name + value)
            key = b'"observation":null'
            if meta.count(key) != 1:
                raise ValueError('Отсутствует место для наблюдения')
            meta = meta.replace(key, b'"observation":{' + b','.join(parts) + b'}', 1)
        return meta + self.index['newline'].encode()


def records(folder, actor=None, first=0, last=1_000_000):
    if (folder/NAME).is_file():
        with Archive(folder/NAME) as archive:
            for i in archive.find(actor, first, last):
                yield archive.line(i)
        return
    path = folder/'decisions.jsonl'
    with (path.open('rb') if path.is_file() else gzip.open(folder/'decisions.jsonl.gz','rb')) as stream:
        for raw in stream:
            if actor is None and first == 0 and last >= 1_000_000:
                yield raw
                continue
            row = json.loads(raw)
            if first <= row['tick'] <= last and (actor is None or row['actor']['value'] == actor):
                yield raw


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder', type=Path)
    parser.add_argument('--actor', type=int)
    parser.add_argument('--first', type=int, default=0)
    parser.add_argument('--last', type=int, default=1_000_000)
    parser.add_argument('--output', type=Path, help='Новый JSONL или JSONL.gz, без параметра только сверка')
    args = parser.parse_args()
    digest = hashlib.sha256()
    count = size = 0
    destination = args.output
    stream = None if not destination else (gzip.open(destination,'xb',compresslevel=1)
                                           if destination.suffix == '.gz' else destination.open('xb'))
    try:
        for raw in records(args.folder,args.actor,args.first,args.last):
            if stream:
                stream.write(raw)
            digest.update(raw)
            count += 1
            size += len(raw)
    finally:
        if stream:
            stream.close()
    print(json.dumps(dict(turns=count,uncompressedBytes=size,sha256=digest.hexdigest())))


if __name__ == '__main__':
    main()
