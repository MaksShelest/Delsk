"""Две регрессии плотного города. Повтор из корня проекта, без модификации состояния игры."""
from pathlib import Path
import argparse
import hashlib
import json
import subprocess


def load(path):
    return json.loads(path.read_text(encoding="utf-8"))


def collect(folder):
    result = {}
    for branch in ("before","shop"):
        path=folder/(branch+".json")
        d=load(path)
        with (folder/(branch+".json.jsonl")).open(encoding="utf-8") as file:
            steps=[]
            for row in map(json.loads,file):
                if row["tick"]>630:
                    break
                if row["tick"]<500 or row["id"] not in (5,8):
                    continue
                actions=[a["kind"] for a in row["actions"] if a["kind"]!="SetVoteChoice"]
                rejected=[f["reasonCode"] for f in row["feedback"] if f["status"]=="Rejected"]
                if actions or rejected:
                    steps.append(dict(tick=row["tick"],actor=row["id"],actions=actions,rejected=rejected))
        health=d["windows"][0]["health"]["actors"]
        actors=[a for a in health if a["key"] in (5,8)]
        assert all(a["paid"]>0 if branch=="shop" else a["paid"]==0 for a in actors)
        assert any("PlotOwned" in r["rejected"] for r in steps)
        result[branch]=dict(ticks=d["ticks"],config=d["configHash"],commands=d["commands"],
                            hash=d["hash"],steps=steps,at1000=actors)
    assert result["before"]["config"]==result["shop"]["config"]
    for branch in ("old","fixed"):
        d=load(folder/(branch+".out"))
        def objects(at):
            return [r for r in d[at]["objects"] if r["id"] in (6557,7236)]
        result[branch]=dict(hash=d["hash"],start=objects("start"),finish=objects("finish"),
                            attempts=[a for a in d["rows"] if a["id"]==6557])
        assert d["from"]==6698 and d["finish"]["tick"]==6798
    assert result["old"]["start"]==result["fixed"]["start"]
    def truck(branch):
        return next(r for r in result[branch]["finish"] if r["id"]==6557)
    assert truck("old")["waitTicks"]==100
    assert truck("fixed")["position"]!=truck("old")["position"]
    assert truck("fixed")["tripId"]!=truck("old")["tripId"]
    src=folder/"before.json.6698.world.json.gz"
    result["snapshotSha256"]=hashlib.sha256(src.read_bytes()).hexdigest()
    return result


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("folder",type=Path)
    parser.add_argument("--old",type=Path)
    parser.add_argument("--new",type=Path)
    args=parser.parse_args()
    args.folder.mkdir(exist_ok=True,parents=True)
    if args.old and args.new:
        for directory,name,route,ticks,checkpoint in [(args.old,"before","old",6900,6698),(args.new,"shop","fixed",1500,1500)]:
            cmd=["dotnet",directory/"bin/Research.Runner.dll"]
            subprocess.run(cmd+["--study-e53","scenarios/vnext/long-tract-v3.json",directory/"p/real-v1-3.json",
                "42","10",str(ticks),"ordinary","detail",args.folder/(name+".json"),str(checkpoint)],check=True)
            with (args.folder/(route+".out")).open("xb") as stream:
                subprocess.run(cmd+["--observe-wait",args.folder/"before.json.6698.world.json.gz","100"],
                               stdout=stream,check=True)
    print(json.dumps(collect(args.folder),indent=2,ensure_ascii=False))
