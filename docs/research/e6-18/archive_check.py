"""Независимая сверка уплотнения закрытого экспорта long42, без изменений источника."""
import argparse
from array import array
import hashlib
import json
from pathlib import Path
import sys
import zipfile

HERE=Path(__file__).resolve().parent
sys.path.insert(0,str(HERE.parents[2]/'scripts'))
from research_decision_archive import Archive, MetadataStream, verify_archive, NAME, LIMIT
from research_analysis import verify_index

# Одноразовая проверка заведомо известного артефакта E6.18.1.
EXPECTED='93eac62430b923ba09282964983a88e7d44d70a46501cef8935992df5d700560'
MARKER='decisions-storage.json'


def sha(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f,'sha256').hexdigest()


def read(z,name):
    if z.getinfo(name).file_size>LIMIT:
        raise ValueError('Превышен размер страницы')
    return json.loads(z.read(name))


def write(z,name,data):
    raw=json.dumps(data,ensure_ascii=True,separators=(',',':')).encode()
    assert len(raw)<=LIMIT
    z.writestr(zipfile.ZipInfo(name),raw,compress_type=zipfile.ZIP_DEFLATED,compresslevel=1)


def pages(count,length):
    return range((count+length-1)//length)


def records(z,key,count,length):
    for i in pages(count,length):
        page=read(z,f'{key}/{i}')
        assert len(page)==min(length,count-i*length)
        yield from page


def reindex(fields,table,sentinel=False):
    for i,ident in enumerate(fields):
        if sentinel and ident==-1:
            continue
        if type(ident)!=int or not 0<=ident<len(table) or table[ident]<0:
            raise ValueError('Некорректная ссылка в архиве')
        fields[i]=table[ident]


def compact(z,output,index):
    count=index['nodes']
    new=array('i')
    back=array('i')
    with zipfile.ZipFile(output/NAME,'x') as out:
        chunk=[]
        for i,node in enumerate(records(z,'nodes',count,2048)):
            if node is None:
                new.append(-1)
                continue
            assert node['kind'] in range(4)
            if node['kind']==0:
                assert isinstance(node['json'],str)
            else:
                if node['kind']==1:
                    assert len(index['shapes'][node.get('shape',0)])==len(node['children'])
                reindex(node['children'],new)
            new.append(len(back))
            back.append(i)
            chunk.append(node)
            if len(chunk)==2048:
                write(out,'nodes/'+str((len(back)-1)//2048),chunk)
                chunk=[]
        if chunk:
            write(out,'nodes/'+str((len(back)-1)//2048),chunk)
        assert len(new)==count and len(back)==7318048 and len(back)<=8_000_000
        for n in pages(len(index['rows']),128):
            turns=read(z,'turns/'+str(n))
            assert len(turns)==min(128,len(index['rows'])-128*n)
            for i,turn in enumerate(turns):
                meta=json.loads(turn['metadata'])
                assert [meta['tick'],meta['actor']['value']]==index['rows'][128*n+i]
                assert len(turn['roots'])==len(index['fields'])
                reindex(turn['roots'],new,True)
            write(out,'turns/'+str(n),turns)
        write(out,'index.json',index|dict(nodes=len(back)))
    return back


def reverse_check(src,dst,index,back):
    assert read(dst,'index.json')==index|dict(nodes=len(back))
    rebuilt=records(dst,'nodes',len(back),2048)
    compared=0
    for i,original in enumerate(records(src,'nodes',index['nodes'],2048)):
        if original is None:
            continue
        assert back[compared]==i
        node=next(rebuilt)
        if node['kind']:
            reindex(node['children'],back)
        assert node==original
        compared+=1
    assert compared==len(back) and next(rebuilt,None) is None
    n=len(index['rows'])
    for original,turn in zip(records(src,'turns',n,128),records(dst,'turns',n,128),strict=True):
        reindex(turn['roots'],back,True)
        assert turn==original


def verify(source,output):
    if not __debug__:
        raise RuntimeError('Проверки требуют Python без -O')
    marker=json.loads((source/MARKER).read_bytes())
    if marker['archiveSha256']!=EXPECTED:
        raise ValueError('Сверка рассчитана только на исходный экспорт long42')
    with (source/NAME).open('rb') as f:
        verify_archive(f,marker)
        with zipfile.ZipFile(f) as z:
            index=read(z,'index.json')
            assert index['version']==1 and index['nodes']==8350214
            assert index['nodePage']==2048 and index['turnPage']==128
            assert len(index['rows'])==marker['turns']==114687
            assert len(z.infolist())==1+len(pages(index['nodes'],2048))+len(pages(marker['turns'],128))
            output.mkdir(parents=True)
            back=compact(z,output,index)
            print('Проверено и записано узлов',len(back),flush=True)
            with zipfile.ZipFile(output/NAME) as dst:
                reverse_check(z,dst,index,back)
    result=marker|dict(archiveSha256=sha(output/NAME),compressedBytes=(output/NAME).stat().st_size)
    (output/MARKER).write_text(json.dumps(result),encoding='utf-8')
    with (output/NAME).open('rb') as f:
        verify_index(f,result,json.loads((source/'export-complete.json').read_bytes()))
    probes=[]
    with Archive(output/NAME) as archive:
        for actor in range(1,12):
            cursors=list(archive.find(actor))
            for cursor in (cursors[0],cursors[-1]):
                line=archive.line(cursor)
                entry=json.loads(line)
                assert [entry['tick'],entry['actor']['value']]==index['rows'][cursor]
                assert entry['observation']
                probes.append(dict(actor=actor,cursor=cursor,tick=entry['tick'],
                                   sha256=hashlib.sha256(line).hexdigest()))
    with MetadataStream(output/NAME,actor=7,detail=True) as stream:
        try:
            stream.seek(next(p['cursor'] for p in probes if p['actor']==8))
        except ValueError:
            pass
        else:
            raise AssertionError('Прочитано чужое решение')
    stats=dict(source=marker,copy=result,sourceSlots=index['nodes'],checkedNodes=len(back),
               nullsRemoved=index['nodes']-len(back),checkedTurns=len(index['rows']),probes=probes)
    (output/'checked.json').write_text(json.dumps(stats,indent=2)+'\n',encoding='utf-8')
    print('Проверены все узлы, все ходы и',len(probes),'полных наблюдений')


if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('source',type=Path)
    p.add_argument('out',type=Path)
    a=p.parse_args()
    verify(a.source,a.out)
