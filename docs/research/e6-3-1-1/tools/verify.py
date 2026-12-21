"""Пересчёт сводки без Runner и без приватных архивов. Запускать без -O."""
import csv
from collections import Counter
import json
from pathlib import Path
from statistics import median
import sys

DATA = Path(__file__).resolve().parents[1] / "data"
FINAL = "62f19348816172710de937e145b2046b099e9eb3"


def read(name):
    return json.loads((DATA / (name + ".json")).read_text())


def table(name):
    with (DATA / (name + ".csv")).open(newline="") as stream:
        return list(csv.DictReader(stream))


def total(rows, field):
    return sum(int(r[field]) for r in rows)


def subset(rows, keys):
    return [r for r in rows if r["run"] in keys]


def verify():
    if not __debug__:
        raise RuntimeError("Для сверки необходимы включённые assert")
    m, design, mixed, pairs = map(read, ["manifest", "design", "mixed", "forks"])
    exp = {r["run"]: r for r in table("experiments")}
    assert exp.keys() == m["runs"].keys() and len(exp) == 38
    previous = json.loads((DATA.parents[1] / "e6-3-1/data/manifest.json").read_text())
    for k in m["archive"]:
        for name in ("configHash", "files", "stateHash", "controllerStateHash", "diagnosticsSha256", "dlls"):
            assert m["runs"][k][name] == previous["runs"][k][name], (k, name)
    ticks = sum(int(e["ticks"]) for k, e in exp.items() if k not in m["archive"])
    assert mixed["zipChecked"] and len(set(mixed["kinds"])) == 4 and mixed["revision"] == FINAL
    assert len(pairs) == 7
    assert [r["seed"] for r in pairs] == design["forks"][:len(pairs)]
    for r in pairs:
        assert r["version"]["revision"] == FINAL and r["haul"]["first"] == r["uninterrupted"]
        t = r["prediction"]["tick"]
        assert r["cost"] == 1 + t + t % 100 + 2 * design["window"]
        for i, size in enumerate((300, 500)):
            a, b = [r[side]["windows"][i] for side in ("haul", "supply")]
            assert a["at"] == b["at"] == size
            assert b["ocf"] - a["ocf"] == r["delta" + str(size)]
    assert sum(r["cost"] for r in pairs) == m["pairs"]
    assert ticks + m["pairs"] + mixed["spec"][3] == m["used"] <= design["limit"]
    for first, second in [("TB", "T1"), ("T3", "T5"), ("TQ", "TX")]:
        a, b = [m["runs"][k] for k in (first, second)]
        assert a["stateHash"] == b["stateHash"] and a["diagnosticsSha256"] == b["diagnosticsSha256"]
        for key in ["events.jsonl", "commands.jsonl"]:
            assert a["files"][key] == b["files"][key]
    people, industries, logistics, windows, goods, assets, stops, decisions = map(table, (
        "participants", "industries", "logistics", "windows", "goods", "assets", "recovery-cases", "decision-summary"))
    for k, e in exp.items():
        info = m["runs"][k]
        group = [v for j, v in m["runs"].items() if j[0] == k[0]]
        for field in ("settingsSha256", "scenarioSha256", "configHash", "t0Sha256", "runtime"):
            assert all(v[field] == info[field] for v in group)
        assert [int(e["seed"]), int(e["players"])] == design["sets"][k[0]]
        assert set(info["controllers"].values()) == {design["policies"][k[-1]]}
        if k in "TQ UX HX NX XX YX XB YB".split():
            assert info["commit"] == FINAL and info["dlls"] == mixed["dlls"]
        if k[-1] == "F":
            assert info["dlls"] == m["runs"]["TF"]["dlls"]
        actors = subset(people, {k})
        assert len(actors) == len(info["controllers"])
        assert median(int(a["capital"]) for a in actors) == float(e["median"])
        rest = sorted(actors, key=lambda a: (-int(a["capital"]), int(a["actor"])))[2:]
        for field, column in (("capital", "rest"), ("operatingCash", "restFlow"), ("sales", "restSales")):
            assert total(rest, field) == int(e[column])
        for fld in "capital operatingCash investment imports inventory sales paidUnits output machineUnits lineTicks".split():
            assert int(e[fld]) == total(actors, fld) == total(subset(industries, {k}), fld), (k, fld)
        for actor in actors:
            def owner(rows):
                return [r for r in rows if r["run"] == k and r["actor"] == actor["actor"]]
            assert len(owner(windows)) == 6
            assert total(owner(windows), "productSalesMinor") == total(owner(goods), "paid") == int(actor["sales"])
            assert total(owner(windows), "outputUnits") == total(owner(goods), "produced") == int(actor["output"])
            assert total(owner(goods), "sold") == int(actor["paidUnits"])
            assert total(owner(logistics), "cycles") == int(actor["transportCycles"])
    result = {"ticks": m["used"], "prospective": {}, "groups": {}}
    for policy in ("f", "flow", "planner"):
        chosen = [p for p in pairs if p["prediction"][policy]]
        result["prospective"][policy] = {"supply": len(chosen), **{
            str(w): sum(p["delta" + str(w)] for p in chosen) for w in (300, 500)}}
    for group, policies in (("TUHN", "ABCFPX"), ("XY", "BFX")):
        for policy in policies:
            keys = ["TQ" if s + policy == "TX" else s + policy for s in group]
            sample = [exp[k] for k in keys]
            act = subset(people, keys)
            trucks = subset(logistics, keys)
            projects = [r for r in subset(assets, keys) if r["goal"] in ("BuyMachine", "BuyTruck")]
            gaps = [int(g["gap"]) for g in subset(stops, keys) if g["resumed"] == "1"]
            fields = """operatingCash sales capital rest restFlow restSales cash inventory investment imports batches
                        output paidUnits manualUnits machineUnits transportCycles delivered crises recovered lineTicks
                        advanced noInputs noBoxes noSpace elsewhere ownerBusy rejected blocked lostOrders unfilled
                        population employed treasuryChange""".split()
            agg = {field: total(sample, field) for field in fields}
            agg.update(keys=keys, median=median(int(a["capital"]) for a in act), medianResumed=median(gaps),
                       productive=total(trucks, "productive"), equipmentWork=total(trucks, "equipmentWorkTicks"),
                       equipmentTicks=total(trucks, "equipmentTicks"), lines=total(act, "lines"),
                       policyBytes=total(subset(decisions, keys), "policyBytes"), projects=len(projects),
                       useful=sum(int(p["useful"]) > 0 for p in projects),
                       statuses=dict(Counter(p["status"] for p in projects)))
            result["groups"][group + "-" + policy] = agg
    return result


if __name__ == "__main__":
    summary = verify()
    if sys.argv[1:] == ["--write"]:
        (DATA / "summary.json").write_text(json.dumps(summary, indent=2, ensure_ascii=False) + "\n")
    assert summary == read("summary")
    print(summary["ticks"], "ticks, 38 Normal worlds, 7 paired decisions and 1 mixed run verified")
