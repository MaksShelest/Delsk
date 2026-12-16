"""Верхние границы резерва на измеренных эпизодах без сырья перед сравнением инвестиций."""
import argparse
import base64
import csv
import gzip
import json
from collections import defaultdict
from pathlib import Path
from statistics import median

SOURCE = Path(__file__).with_name("supply_gaps.csv")


def extract(save):
    data = gzip.decompress(base64.b64decode(json.loads(save.read_text())["payloadJson"]))
    world = json.loads(json.loads(data)["worldJson"])
    config = world["config"]
    print(world["stateHash"], world["tick"])
    assert config["labor"]["stepTicks"] == 10
    recipes = {r["id"]: r for r in config["recipes"]}
    lines = {}
    paid, gaps = {}, {}
    for e in world["events"]:
        group, tick = e["entityId"], e["tick"]
        if e["type"] == "WorkshopBatchStarted":
            lines[int(e["reasonCode"])] = recipes[e["itemId"]]
        if group not in lines:
            continue
        if e["type"] == "WagesPaid":
            paid[group] = tick
        if e["type"] != "EmploymentAssessed":
            continue
        # Короткая партия может целиком пройти между двумя кадровыми шагами.
        if group in gaps and (e["reasonCode"] != "NoInputs" or gaps[group][1] != paid[group]):
            start, last, r = gaps.pop(group)
            if e["reasonCode"] == "Ready" or last != paid[group]:
                yield dict(line=group, recipe=r["id"], full=r["requiredStaff"], minimum=r["minimumStaff"],
                           last=last, start=start, ready=tick)
        if e["reasonCode"] == "NoInputs" and group in paid and 0 <= tick - paid[group] < 10:
            gaps.setdefault(group, (tick, paid[group], lines[group]))


def bound(full, elapsed, retain, leave):
    if elapsed >= leave:
        return 0
    return full - full * max(0, elapsed - retain)**2 // (leave - retain)**2


def compare(rows):
    recent = defaultdict(list)
    result = defaultdict(list)
    for r in rows:
        key = r["recipe"]
        start, ready, last = (int(r[k]) for k in ("start", "ready", "last"))
        full, least = int(r["full"]), int(r["minimum"])
        history = recent[r["line"]]
        adaptive = min(120, max(60, median(history[-3:]))) if len(history) >= 3 else 60
        history.append(ready - start)
        for option, keep, leave in [("60/180", 60, 180), ("median", adaptive, adaptive + 120),
                                    ("120/300", 120, 300)]:
            capacity = [bound(full, t - last, keep, leave) for t in range(start, ready, 10)]
            for label in (key, "total"):
                result[(label, option)].append((ready - start, capacity[-1] >= least, sum(capacity), len(capacity)))
    print("recipe,policy,n,medianGap,ready,reserve,steps")
    for (recipe, option), values in sorted(result.items()):
        durations, restart, reserve, steps = zip(*values)
        print(recipe, option, len(values), median(durations), sum(restart), sum(reserve), sum(steps), sep=",")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--save", type=Path)
    args = parser.parse_args()
    with SOURCE.open(encoding="utf-8") as f:
        rows = list(csv.DictReader(f))
    if args.save:
        extracted = [{k: str(v) for k, v in row.items()} for row in extract(args.save)]
        if extracted != rows:
            raise SystemExit("В этом сохранении другие эпизоды снабжения")
    compare(rows)
