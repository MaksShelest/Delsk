"""Влияние предложения улучшить лавку. Контроль без предложения для всех V15."""
from pathlib import Path
import shutil
import subprocess
import sys
import zipfile
from collections import Counter

from report import emit, save, rows, read
from shop_result import divergence
from study import SALES, GRANTS, CAPEX, IMPORT

HERE=Path(__file__).resolve().parent


def measure(data, start, actor):
    state=read(data/'final-state.json')
    summary=read(data/'summary.json')
    assert summary['status']=='succeeded' and state['tick']>=start+20000
    ids={p['accountId']['value']:p['id']['value'] for p in state['participants']}
    boxes={(start+n,who):Counter() for n in (5000,10000,20000) for who in (0,actor)}
    for entry in rows(data/'ledger.jsonl'):
        t=entry['tick']
        if t<=start: continue
        if t>start+20000: break
        reason=entry['reason'].split(':')[0]
        amount=entry['amountMinor']
        debit=ids.get(entry['debitAccount']['value'])
        credit=ids.get(entry['creditAccount']['value'])
        for (stop,who),box in boxes.items():
            if t>stop: continue
            if reason in SALES and credit and (not who or credit==who):
                box[SALES[reason]]+=amount
                box['paid']+=amount
            if reason in IMPORT and (not who or debit==who): box['imports']+=amount
            for a,factor in ((debit,-1),(credit,1)):
                if not a or (who and a!=who) or reason in GRANTS: continue
                if factor<0 and reason in CAPEX: box['investment']+=amount
                else: box['operating']+=amount*factor
    for (stop,who),box in boxes.items():
        box['after']=box['operating']-box['investment']
        yield dict(world=data.parent.name,start=start,end=stop,actor=who,
                   **{k:box[k]/100 for k in ('paid','resident','municipal','b2b','export','tech',
                                           'imports','operating','investment','after')},
                   finalTick=state['tick'],hash=summary['stateHash'])


def check(archive,root):
    control=root/'NoShop'
    work=root/'isolated'
    work.mkdir(parents=True)
    subprocess.run(['git','archive','HEAD','-o',root/'code.tar'],check=True)
    subprocess.run(['tar','-xf',root/'code.tar','-C',work],check=True)
    path=work/'src/Agents.Algorithmic/EntrepreneurV2/Market/ShopDevelopment.cs'
    proposal='if (best!=null && b.Memory.Proposals.Count<32) b.Memory.Proposals.Add(best);'
    text=path.read_text()
    assert text.count(proposal)==1
    path.write_text(text.replace(proposal,'// Контроль. Не предлагать улучшение лавки.'))
    subprocess.run(['dotnet','restore','src/Research.Runner','--locked-mode'],cwd=work,check=True)
    subprocess.run(['dotnet','build','src/Research.Runner','-c','Release','--no-restore','-o','runner'],cwd=work,check=True)
    subprocess.run([sys.executable,HERE/'run.py',control,'G','--ticks','40000','--interval','10000',
                    '--dll',work/'runner/Research.Runner.dll'],check=True)
    live=root/'G42/run'
    live.mkdir(parents=True)
    with zipfile.ZipFile(archive) as z:
        for name in ('commands.jsonl','ledger.jsonl','events.jsonl','final-state.json','summary.json'):
            with z.open('G42/run/'+name) as src,(live/name).open('xb') as dest:
                shutil.copyfileobj(src,dest)
    out=root/'tables'
    diff=divergence(live,control/'run')
    actor=diff['first']['authenticatedActor']['value']
    save(out,'shop-divergence',[diff])
    save(out,'shop-result',(v for d in (live,control/'run') for v in measure(d,diff['tick'],actor)))
    shops={b['id']['value'] for b in read(live/'final-state.json')['buildings'] if b['typeId']=='shop'}
    save(out,'shop-upgrades',(dict(world=d.parent.name,tick=x['tick'],actor=(x.get('actorId') or {}).get('value'),
                                  shop=x['entityId'],level=x['reasonCode'],amountMinor=x['amountMinor'])
        for d in (live,control/'run') for x in rows(d/'events.jsonl')
        if x['type']=='BuildingUpgraded' and x['entityId'] in shops and x['tick']<=40000))
    emit(out)


if __name__=='__main__':
    check(*map(Path,sys.argv[1:]))
