"""Локальная выдача архивов C из зафиксированной попытки. Runner не запускается."""
import hashlib
from pathlib import Path
import io
import json
import re
import shutil
import sys
import tempfile
import threading
import time
from urllib.parse import urlencode
from urllib.request import Request, urlopen
import zipfile

DOC=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(DOC.parents[2]/'scripts'))
from research_lab import Lab, write
from research_lab_server import make_server

with tempfile.TemporaryDirectory() as temp:
    root=Path(temp).resolve()
    job=dict(id='arm-0-s42-r0',attempt=1,seed=42,arm='arm-0',status='succeeded',ticks=6000,
             recording='normal',mode='algorithmic',indexedHistory=True)
    plan=json.loads((DOC/'plans/C.json').read_bytes())
    plan['ticks']=6000
    data=dict(id='test', job=job['id'], attempt=1)
    series=dict(id='test',plan=plan,jobs=[job])
    write(root/'queue.json',[series])
    write(root/'test/series.json',series)
    shutil.copytree(Path(sys.argv[1])/'base-C/run',root/'test/runs'/job['id']/'1')
    lab=Lab(root)
    server=make_server(lab,0)
    threading.Thread(target=server.serve_forever,daemon=True).start()
    try:
        base=f'http://127.0.0.1:{server.server_port}'
        with urlopen(base+'/') as response:
            token=re.search("const token='([^']+)'", response.read().decode())[1]

        def call(path, body=None, raw=False):
            query=Request(base+'/api/exports'+path,json.dumps(body).encode() if body else None,{'X-Lab-Token':token})
            with urlopen(query,timeout=30) as r:
                return r.read() if raw else json.load(r)

        start=time.monotonic()
        lab.exports.finished('test',job)
        while time.monotonic()-start<180:
            tasks=call('?'+urlencode(data))['jobs']
            if tasks and tasks[0]['state'] in ('failed','ready'):
                break
            time.sleep(.05)
        t=tasks[0]
        assert t['state']=='ready' and not t['incomplete'], t
        stats=dict(rowsLowerBound=t['rows'],expandedBytes=t['verified'],materials=t['materials'],
                   seconds=t['seconds'],coldSeconds=t['elapsed'],repeatMs=[])
        for _ in range(5):
            mark=time.monotonic()
            hit=call('',data)
            assert hit['uid']==t['uid'] and hit['hits']>0
            raw=call('/file?'+urlencode(dict(data,uid=t['uid'])),raw=True)
            stats['repeatMs'].append(round((time.monotonic()-mark)*1000,3))
            with zipfile.ZipFile(io.BytesIO(raw)) as z:
                assert not z.testzip() and json.loads(z.read('manifest.json'))['tick']==6000
            digest=hashlib.sha256(raw).hexdigest()
            assert stats.setdefault('digest',digest)==digest
        (DOC/'data/export.json').write_text(json.dumps(stats,ensure_ascii=False,indent=2)+'\n')
        print(stats)
    finally:
        server.shutdown()
        server.server_close()
