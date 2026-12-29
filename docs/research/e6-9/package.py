"""Экспорт первичных выходов без DLL, временных файлов и дублирующих checkpoint."""
import json
from pathlib import Path
import sys
from zipfile import ZipFile, ZIP_DEFLATED
from compare import DOC
from evidence import read, sha

REQUIRED=['manifest.json','economy-diagnostics.json','events.jsonl','ledger.jsonl','commands.jsonl',
          'summary.json','scenario.json','final-state.json','run-progress.json','performance.jsonl',
          'decisions-storage.json','controllers.json','economy-profile.json','resolved-settings.json']


def pack(root,destination):
    index=read(DOC/'data/protocol.json')
    expected={(c['series'],c['case']):c['files'] for c in index}
    for path in read(DOC/'data/validation.json'):
        expected.setdefault(tuple(path['case'].rpartition('/')[::2]), {})
    with ZipFile(destination,'w',ZIP_DEFLATED,compresslevel=3,allowZip64=True) as z:
        profiles=set()
        for (batch,name),hashes in sorted(expected.items()):
            folder=root/batch/name
            meta=read(folder/'cost.json')
            assert meta['exit']==0
            for f in ['cost.json','game.json','controllers.json']:
                z.write(folder/f,(folder/f).relative_to(root))
            for f in REQUIRED:
                file=folder/'run'/f
                if name.startswith("resumed") and f in ("economy-profile.json","resolved-settings.json"):continue
                if f in hashes:assert sha(file)==hashes[f]
                z.write(file,file.relative_to(root))
            if '--economy' in meta['command']:
                profile=root/batch/'profiles'/Path(meta['command'][meta['command'].index('--economy')+1]).name
                if profile not in profiles:
                    assert sha(profile)==meta['profile']
                    z.write(profile,profile.relative_to(root))
                    profiles.add(profile)
        z.write(DOC/'data/protocol.json','protocol.json')
        z.write(DOC/'data/validation.json','validation.json')
    with ZipFile(destination) as result:
        assert result.testzip() is None
        print(len(expected),len(result.infolist()),destination.stat().st_size)


if __name__=='__main__':pack(Path(sys.argv[1]),Path(sys.argv[2]))
