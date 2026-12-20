"""Проверка состава версии 4 для переносимого экспорта и диагностики лаборатории."""
import base64
import hashlib
import json
import re
import zlib

MIB = 1024**2


def pages(value, directory=None):
    raw = value['payloadJson'].encode()
    if len(raw) > MIB//4 or hashlib.sha256(raw).hexdigest() != value['sha256']:
        raise ValueError('Повреждён индекс страниц')
    index = json.loads(raw)
    inline = value.get('pages')
    if not isinstance(index,list) or not 1 <= len(index) <= 1056 or (
            inline is not None and (not isinstance(inline,list) or len(index) != len(inline))):
        raise ValueError('Неверный комплект страниц')
    packed = plain = 0
    for i, page in enumerate(index):
        digest, n, length = page['sha256'], page['bytes'], page['plain']
        if (not re.fullmatch('[a-f0-9]{64}',digest) or type(n) is not int or type(length) is not int
                or not 18 <= n <= 2*MIB or not 1 <= length <= MIB):
            raise ValueError('Неверная граница страницы')
        packed += n
        plain += length
        if packed > 128*MIB or plain > 1024*MIB:
            raise ValueError('Превышен размер комплекта')
        path = None
        if inline is not None:
            data = base64.b64decode(inline[i],validate=True)
        else:
            if directory is None:
                raise ValueError('Нужны внешние страницы')
            path = directory/(digest+'.gz')
            if path.resolve() != path or not path.is_file() or path.stat().st_size != n:
                raise ValueError('Недоступна страница восстановления')
            with path.open('rb') as source:
                data = source.read(n+1)
        if len(data) != n or hashlib.sha256(data).hexdigest() != digest:
            raise ValueError('Не совпала контрольная сумма страницы')
        yield path, data, length


def unpack(data, length):
    stream = zlib.decompressobj(31)
    block = stream.decompress(data,length+1)
    if len(block) != length or not stream.eof or stream.unused_data:
        raise ValueError('Неверная длина распакованной страницы')
    return block
