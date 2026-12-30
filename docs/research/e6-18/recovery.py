"""Доказательства непрерывности при штатном сохранении между частями опыта."""
import hashlib
import json
from pathlib import Path


def load(path):
    return json.loads(path.read_bytes())


def prefix(earlier,complete):
    digest=hashlib.sha256()
    with earlier.open('rb') as a,complete.open('rb') as b:
        while chunk:=a.read(1024*1024):
            if b.read(len(chunk))!=chunk:
                raise ValueError(f'Нарушено начало истории {earlier.name}')
            digest.update(chunk)
    return digest.hexdigest()


def source(folder):
    meta=load(folder/'cost.json')
    cmd=meta['command']
    if '--load' not in cmd:
        return folder
    checkpoint=Path(cmd[cmd.index('--load')+1])
    if not checkpoint.is_file():
        # При переносе рабочего дерева сохраняется относительное расположение.
        checkpoint=folder.parent.parent/folder.name/'recovery.json'
    if checkpoint.name!='recovery.json' or checkpoint.parent.name!=folder.name:
        raise ValueError('Не найдено начало данного запуска')
    return checkpoint.parent


def split_run(folder,meta,summary):
    first=source(folder)
    if first==folder or '--load' not in meta['command']:
        return meta,None
    m=load(first/'cost.json')
    previous=first/'run'
    current=folder/'run'
    p=load(previous/'run-progress.json')
    q=load(current/'run-progress.json')
    if m.get('exit')!=2 or p['checkpointTick']!=p['tick']:
        # Для произвольного восстановления после сбоя может отсутствовать
        # полный экспорт первой части. Не приписываем ей сверку префикса.
        return meta,None
    old=load(previous/'summary.json')
    assert old['status']=='cancelled' and p['status']=='cancelled'
    assert old['tick']==p['tick']==q['startTick'] and q['tick']==summary['tick']
    assert p['target']==q['target']==summary['tick'] and p['configHash']==q['configHash']
    assert m['dlls']==meta['dlls']
    assert load(previous/'scenario.json')==load(current/'scenario.json')
    digest=lambda file:hashlib.sha256(file.read_bytes()).hexdigest()
    first_part=dict(world=folder.name,at=old['tick'],end=summary['tick'],state=old['stateHash'],
                    config=p['configHash'],save=digest(first/'recovery.json'),
                    diagnostics=digest(first/f"recovery.json.economy-t{old['tick']}.json"),
                    cpu1=m['cpu'],cpu2=meta['cpu'],seconds1=m['seconds'],seconds2=meta['seconds'],
                    rssKiB1=m['rssKiB'],rssKiB2=meta['rssKiB'])
    for k in ('commands','events','ledger'):
        first_part[k]=prefix(previous/(k+'.jsonl'),current/(k+'.jsonl'))
    total=meta|{k:round(m[k]+meta[k],3) for k in ('cpu','seconds')}
    total['rssKiB']=max(m['rssKiB'],meta['rssKiB'])
    return total,first_part
