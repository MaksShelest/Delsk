"""Проверка всех контрольных точек L42, L100 и L101 из корня опыта."""
import hashlib
import json
from pathlib import Path
import sys
import zipfile


def check(root,letter="L",generation="V16"):
    for seed,limit in ((42,70000),(100,20000),(101,20000)):
        for t in range(10000,limit,10000):
            path=root/f'{letter}{seed}-{t}.zip'
            with zipfile.ZipFile(path) as a:
                assert a.testzip() is None
                plan=json.loads(a.read('lab.json'))
                assert plan['seeds']==[seed] and plan['ticks']==limit and set(plan['generations'].values())=={generation}
                header=json.loads(a.read('recovery.json'))
                state=json.loads(a.read(f'recovery.json.economy-t{t}.json'))
                assert state['tick']==t and not any(w['living']['errorMinor'] for w in state['industrial']['windows'])
                with a.open(f'recovery.json.decisions-t{t}.zip') as stream, zipfile.ZipFile(stream) as diary:
                    assert json.loads(diary.read('index.json'))['state']==state['stateHash']
                    assert diary.testzip() is None
                for part in json.loads(header['payloadJson']):
                    key=part['sha256']
                    raw=a.read('recovery.json.parts/'+key+'.gz')
                    assert len(raw)==part['bytes'] and hashlib.sha256(raw).hexdigest()==key
            with path.open('rb') as f:
                print(path.name,state['stateHash'],hashlib.file_digest(f,'sha256').hexdigest(),flush=True)


if __name__=='__main__':
    check(Path(sys.argv[1]))
