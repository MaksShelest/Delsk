"""Если нет копий E4.3, однократно сохранить промежуточные точки обычного плана."""
import os, shutil, sys, time
from pathlib import Path
sys.path.insert(0,str(Path("scripts").resolve()))
from research_lab import Lab, read

out=Path(os.environ["E44_INPUT"]).resolve()
out.mkdir(parents=True,exist_ok=True)
plan=read(Path("docs/research/e4-3/plan.json"))
plan.update(ticks=20000,timeoutSeconds=1400)
lab=Lab(out/"control")
key=lab.enqueue(plan)
job=lab.views.series(key)["jobs"][0]
folder=lab.workspace/key/"runs"/job["id"]
needed={1000,9000,15000,19000}
lab.start()
thread=lab.thread
while thread and thread.is_alive():
    time.sleep(.5)
    try:
        tick=read(folder/"1/run-progress.json").get("checkpointTick")
    except (ValueError,OSError):
        continue
    if tick in needed:
        suffix=f".economy-t{tick}.json"
        if not (folder/("1-world.save.json"+suffix)).exists():
            continue
        for ext in ["",suffix]:
            shutil.copyfile(folder/("1-world.save.json"+ext),out/f"t{tick}.json{ext}")
        needed.remove(tick)
assert not needed and job["status"]=="succeeded", (needed,job["status"])
