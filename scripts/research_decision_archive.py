"""Индекс Normal. На диске только версии доступных контроллеру полей, без обращения к текущему миру."""
import argparse
from array import array
from collections import OrderedDict
import gzip
import hashlib
import json
import re
import sys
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
    text = text.replace(r'\"', r'\u0022')
    return re.sub(r'\\u[0-9a-f]{4}', lambda m: m[0][:2]+m[0][2:].upper(),text).encode()


def verify_archive(stream, storage):
    import hmac
    if (storage.get('version') != 2 or storage.get('format') != 'indexed-dag'
            or stream.seek(0, 2) != storage.get('compressedBytes')):
        raise ValueError('Неверный формат или размер архива решений')
    stream.seek(0)
    digest = hashlib.sha256()
    for block in iter(lambda:stream.read(MIB), b''):
        digest.update(block)
    if not hmac.compare_digest(digest.hexdigest(), str(storage.get('archiveSha256'))):
        raise ValueError('Не совпала контрольная сумма архива решений')
    stream.seek(0)


class NodePage:
    """Сохраняем исходную строку и смещения, без тысячи живых словарей на страницу."""
    def __init__(self, raw, maximum):
        self.text = raw.decode('utf-8').strip()
        decoder = json.JSONDecoder()
        self.bounds = array('I')
        i = 0
        # Смещения указывают на значения внутри массива.
        while i < len(self.text) and self.text[i] == ('[' if i == 0 else ','):
            if len(self.bounds) >= maximum*2 or i+1 >= len(self.text):
                raise ValueError('Некорректная длина страницы узлов')
            i = json.decoder.WHITESPACE.match(self.text,i+1).end()
            self.bounds.append(i)
            _, i = decoder.raw_decode(self.text,i)
            self.bounds.append(i)
            i = json.decoder.WHITESPACE.match(self.text,i).end()
        if i != len(self.text)-1 or not self.text.endswith(']') or not self.bounds:
            raise ValueError('Некорректная страница узлов')
        self.bytes = sys.getsizeof(self.text)+sys.getsizeof(self.bounds)

    def __getitem__(self, i):
        i *= 2
        if i+1 >= len(self.bounds):
            raise ValueError('Нет узла на странице')
        return json.loads(self.text[self.bounds[i]:self.bounds[i+1]])


class Archive:
    def __init__(self, path):
        self.path = path
        self.cache = OrderedDict()
        self.pages = OrderedDict()
        self.node_pages = OrderedDict()
        self.page_bytes = 0
        self.cached = 0

    def __enter__(self):
        if self.path.is_symlink() or self.path.stat().st_size > 1024*MIB:
            raise ValueError('Некорректный архив решений')
        marker = self.path.with_name('decisions-storage.json')
        if marker.is_symlink() or marker.stat().st_size > MIB:
            raise ValueError('Некорректное описание журнала')
        storage = json.loads(marker.read_bytes())
        with self.path.open('rb') as source:
            verify_archive(source,storage)
        self.file = zipfile.ZipFile(self.path)
        try:
            self.index = self._read('index.json')
            index = self.index
            if (index['version'] != 1 or index['nodePage'] != 2048 or index['turnPage'] != 128
                    or not 0 <= index['nodes'] <= 8_000_000 or index['newline'] not in ('\n','\r\n')
                    or len(index['rows']) > 2_000_000):
                raise ValueError('Неизвестный формат индекса')
            self.rows = index['rows']
            if len(self.rows) != storage['turns']:
                raise ValueError('Число решений не совпадает с индексом')
            self.fields = [quoted(k) + b':' for k in index['fields']]
            self.shapes = [[quoted(k) + b':' for k in names] for names in index['shapes']]
            return self
        except BaseException:
            self.file.close()
            raise

    def __exit__(self, *_):
        self.file.close()
        self.pages.clear()
        self.node_pages.clear()
        self.page_bytes = 0
        self.cache.clear()
        self.cached = 0

    def _read(self, name, *, raw=False):
        if self.file.getinfo(name).file_size > LIMIT:
            raise ValueError('Превышен размер страницы истории')
        data = self.file.read(name)
        return data if raw else json.loads(data)

    def _entry(self, table, ident):
        size = self.index['turnPage' if table == 'turns' else 'nodePage']
        name = f'{table}/{ident//size}'
        if table == 'nodes':
            if name in self.node_pages:
                self.node_pages.move_to_end(name)
                return self.node_pages[name][ident % size]
            page = NodePage(self._read(name,raw=True),size)
            self.node_pages[name] = page
            self.page_bytes += page.bytes
            while self.page_bytes > 96*MIB or len(self.node_pages) > 1024:
                self.page_bytes -= self.node_pages.popitem(last=False)[1].bytes
            return page[ident % size]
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
        return b''.join(self.chunks(i,observation))

    def chunks(self, i, observation=True, measure=None):
        if not 0 <= i < len(self.rows):
            raise ValueError('Запись решения отсутствует')
        entry = self._entry('turns', i)
        meta = entry['metadata'].encode()
        row = json.loads(meta)
        if [row['tick'],row['actor']['value']] != self.rows[i] or len(self.fields) != len(entry['roots']):
            raise ValueError('Индекс решения не совпадает с записью')
        if observation:
            key = b'"observation":null'
            if meta.count(key) != 1:
                raise ValueError('Отсутствует место для наблюдения')
            head, tail = meta.split(key)
            yield head + b'"observation":{'
            size = len(meta)
            comma = b''
            for pos,(name,root) in enumerate(zip(self.fields,entry['roots'])):
                if root != -1:
                    value = self._render(root)
                    size += len(name) + len(value) + 1
                    if size > LIMIT:
                        raise ValueError('Превышен размер решения')
                    if measure is not None:
                        measure(pos,root,len(value))
                    yield comma + name
                    yield value
                    comma = b','
            yield b'}' + tail
        else:
            yield meta
        yield self.index['newline'].encode()


class MetadataStream(Archive):
    """Курсор в индексированном журнале измеряется номерами ходов."""
    def __init__(self,path, actor=None, first=0, last=1_000_000, detail=False):
        super().__init__(path)
        self.actor, self.first, self.last, self.detail = actor, first, last, detail

    def seek(self, cursor):
        self.items = self.find(self.actor,self.first,self.last,cursor)
        self.current = next(self.items,None)
        if self.detail and self.current != cursor:
            raise ValueError('Запись решения отсутствует')

    def tell(self):
        return len(self.rows) if self.current is None else self.current

    def peek(self, _):
        return self.current is not None

    def readline(self, *_):
        if self.current is None:
            return b''
        line = self.line(self.current, observation=False)
        self.current = next(self.items,None)
        return line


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
