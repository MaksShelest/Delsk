"""Сводка и строгая сверка артефактов. timings в мс, память в байтах."""
from pathlib import Path
import json, os, sys

data=Path(os.environ["E44_DIR"])
def read(label):
    return json.loads((data/(label+".json")).read_text())

def diff(m, start, end, scale=1):
    return round((m[end]["ms"]-m[start]["ms"])/scale,3)

def compact(r,n):
    m=r["Marks"]
    b,e=m["warm"],m["steady"]
    phases={}
    for k,v in e["phases"].items():
        if k.startswith("field-"):
            continue
        w=b["phases"].get(k,{})
        phases[k]=[round(v[f]-w.get(f,0),4) for f in ("Calls","Milliseconds","AllocatedBytes")]
    a=dict(load=diff(m,"loading","loaded"), restore=diff(m,"loaded","restored"),
           startup=diff(m,"start","run"),warm=diff(m,"run","warm"), steady=diff(m,"warm","steady"),
           msPerTick=diff(m,"warm","steady",n), checkpoint=diff(m,"save","saved"), export=round(r["export"],2),
           collections=[i-j for i,j in zip(e["collections"],b["collections"])],
           heap=[b["heap"],e["heap"]],rss=[b["rss"],e["rss"]],peak=m["end"]["peak"],
           phases=phases,loadBytes=m["loaded"]["allocated"]-m["loading"]["allocated"])
    for k in ["cpu","allocated","pause"]:
        a[k]=round(e[k]-b[k],3)
    if "probe" in r:
        p=r["probe"]
        a.update(visits=p["Counts"], details={k:[c,round(t*1000/p["Frequency"],4),v] for k,(c,t,v) in p["Costs"].items()})
    return a

out=dict(builds={},inputs={},identity={},measurements={})
for label in sys.argv[1:]:
    root=read(label)
    name=root["variant"]
    t=str(root["tick"])
    n=root["length"]
    key=t+"-"+str(int(t)+root["warm"]+n)
    assert out["builds"].setdefault(name,root["binaries"])==root["binaries"]
    assert out["inputs"].setdefault(t,root["input"])==root["input"]
    batch=dict(build=name, window=key,flags=root["flags"],warmTicks=root["warm"],ticks=n,wallSeconds=root["durations"],
               peakRssSum=root["peakRssSum"],runs=[])
    for run in root["runs"]:
        runtime={k:run[k] for k in ["IsServerGC","LatencyMode","TotalAvailableMemoryBytes","ProcessorCount","runtime"]}
        assert out.setdefault("runtime",runtime)==runtime
        ident={k:run[k] for k in ["state","controllers","decisions","turns","save"]}
        excluded={"summary.json","manifest.json","run-progress.json","performance.jsonl","host-profile.json","export-complete.json"}
        ident["sha256"]={k:v for k,v in run["files"].items() if k not in excluded}
        prev=out["identity"].setdefault(key,ident)
        if prev!=ident:
            print(label,[k for k in ident if prev[k]!=ident[k]], [k for k,v in ident["sha256"].items() if prev["sha256"].get(k)!=v])
            raise ValueError("different results")
        batch["runs"].append(compact(run,n))
    out["measurements"][label]=batch
(data/"windows.json").write_text(json.dumps(out,ensure_ascii=False,sort_keys=True,separators=(",",":"))+"\n")
