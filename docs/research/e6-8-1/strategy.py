"""Посмертный разбор решений, которые движок сохранил с объяснением стратегии."""
import json,sys
from collections import Counter,defaultdict
from zipfile import ZipFile
from pathlib import Path
from collect import DATA, read, sha, write

def selected(key):
    return int(key.split('-')[2])>6000 or key[0] in 'HI' or key in ('A-42-6000-fast','C-42-6000-fast')

def analyze(root,dest=DATA):
    result=[]
    checks=[]
    for case in read(dest/'protocol.json'):
        key=case['case']
        if not selected(key):continue
        folder=root/('control' if 'controlSource' in case else 'final')/case.get('controlSource',key)/'run'
        info=read(folder/'decisions-storage.json')
        archive=folder/'decisions.dag.zip'
        assert sha(archive)==info['archiveSha256']
        decisions=0
        windows=defaultdict(Counter)
        reviews=set()
        signals={}
        with ZipFile(archive) as z:
            pages=sorted((n for n in z.namelist() if n.startswith('turns/')),key=lambda s:int(s.split('/')[1]))
            for name in pages:
                for turn in json.loads(z.read(name)):
                    metadata=json.loads(turn['metadata'])
                    decisions+=1
                    step=metadata['decision'] or {}
                    actor=metadata['actor']['value']
                    tick=metadata['tick']
                    end=min((tick//6000+1)*6000,int(key.split('-')[2]))
                    stats=windows[end,actor]
                    stats['recorded']+=1
                    b=step.get('business')
                    if not b:continue
                    stats['explained']+=1
                    stamp=(actor,b['reviewAt'])
                    if stamp not in reviews:
                        reviews.add(stamp)
                        stats['reviews']+=1
                        stats['review.'+(b['review'] or 'Empty').partition(' ')[0]]+=1
                    if not step.get('candidates'):continue
                    stats['selected.'+step['goal']]+=1
                    for goal in {x['goal'] for x in step['candidates']}:
                        stats['listed.'+goal]+=1
                    if step['goal'] in ('CancelNeed','RequestWholesale','SupplySignal'):
                        lot=(actor,b['item'])
                        if lot in signals:
                            previous,at=signals[lot]
                            if tick-at<=20 and (previous=='CancelNeed')!=(step['goal']=='CancelNeed'):
                                stats['changedWithin20']+=1
                        signals[lot]=step['goal'],tick
        assert decisions==info['turns']
        checks.append(dict(world=key,turns=decisions,digest=info['archiveSha256']))
        for (end,a),counter in sorted(windows.items()):
            result.append(dict(world=key,end=end,actor=a,**dict(sorted(counter.items()))))
    write(dest/'strategy.csv',result)
    write(dest/'decision_files.csv',checks)

if __name__=='__main__':analyze(*map(Path,sys.argv[1:]))
