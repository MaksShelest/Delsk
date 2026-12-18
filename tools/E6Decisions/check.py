"""Проверка решений и покупок M2. Нужен Python 3.10+, стандартная библиотека."""
from collections import Counter
import csv
import gzip
import json
from pathlib import Path
import sys

run, out = map(Path, sys.argv[1:3])
read = lambda name: json.loads((run / name).read_text(encoding="utf-8"))
names = {"ShopRevenue", "ResidentPurchase", "MunicipalFood", "CapitalSaleSettled",
         "ProvincialOutputPurchased", "DeliveryReceived"}

def read_lines(name):
    with (run / name).open("rb") as stream:
        return [json.loads(line) for line in stream]

def pick(stream):
    for line in stream:
        if b'"kind":"BuyVehicle"' in line:
            turn = json.loads(line)
            if any(a["kind"] == "BuyVehicle" for a in turn["decision"]["actions"]):
                yield turn

def table(name, rows):
    with (out / ("decision-" + name + ".csv")).open("w", encoding="utf-8", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=list(rows[0]), lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)

def longest(values):
    maximum = run = 0
    for value in values:
        run = run + 1 if value else 0
        maximum = max(maximum, run)
    return maximum

def total(events, key="quantity"):
    return sum(e[key] for e in events)

def actor_events(actor):
    return [e for e in events if e["actorId"] and e["actorId"]["value"] == actor]

def product_payments(rows, item):
    return [e for e in rows if e["type"] in names and e["itemId"] == item and e["amountMinor"] > 0]

def purchase(turn):
    t = turn["tick"]
    actor = turn["actor"]["value"]
    action, = turn["decision"]["actions"]
    key, = turn["commandIds"]
    assert commands[key]["action"] == action and commands[key]["issuedAtTick"] == t
    o = turn["observation"]
    e, = o["enterprises"]
    recipe, = [r for r in o["map"]["recipes"] if r["id"] == e["recipeId"]]
    item = recipe["outputItem"]
    prices = {i["id"]:i["basePriceMinor"] for i in o["map"]["items"]}
    parts = sum(i["quantity"] * prices[i["itemId"]] for i in recipe["inputs"])
    units = [s for i in o["inventories"] for s in i["stock"] if s["itemId"] == item]
    free = sum(s["quantity"] - s["reserved"] for i in o["inventories"] if i["id"] == e["outputId"]
               for s in i["stock"] if s["itemId"] == item)
    batches = e["completedBatches"]
    proxy = max(0, batches * recipe["outputQuantity"] - free)
    offers = [a for a in o["capitalOffers"] if a["itemId"] == item and a["remainingQuantity"] > 0]
    price = min(prices[item],max((a["unitPriceMinor"] for a in offers), default=0))
    scale = o["economics"]["workshops"]["cyclePercent"]
    wage, = [g["wageMinor"] for g in o["employmentGroups"] if g["id"] == e["id"]]
    payroll = (((wage * 10000 + scale // 2) // scale)*recipe["requiredStaff"]*recipe["fullStaffTicks"] + 99)//100
    cost = payroll + recipe["energyPerBatchMinor"]
    own = actor_events(actor)
    past = [v for v in own if v["tick"] <= t]
    paid = product_payments(past, item)
    tax = sum(v["amountMinor"] for v in ledger if v["tick"] <= t and v["reason"] == "SalesTax"
              and v["debitAccount"] == o["account"]["id"])
    other = total([v for v in past if v["type"] in names and v["itemId"] != item], "amountMinor")
    delivered, = [v for v in own if v["commandId"] == key and v["type"] == "VehiclePurchased"]
    accepted, = [v for v in own if v["commandId"] == key and v["type"] == "CommandAccepted"]
    assert delivered["itemId"] == action["equipmentTypeId"]
    last = delivered["tick"]
    target = "RouteUnloaded" if action["equipmentTypeId"] == "sputnik20" else "EquipmentCycleCompleted"
    productive = [v["tick"] for v in own if v["tick"] >= last and v["type"] == target]
    result = dict(actor=actor,decision=t,command=key,model=action["equipmentTypeId"],listing=action.get("vehicleId",0),
        status=e["reasonCode"],available=o["account"]["availableMinor"],unemployed=o["unemployed"],item=item,
        batches=batches,batch=recipe["outputQuantity"],produced=total([v for v in past if v["type"]=="ProductionCompleted"
        and v["itemId"] == item]),allStock=total(units),free=free,proxy=proxy,paid=total(paid),
        demand=total(offers,"remainingQuantity"),assumedPrice=price,gross=total(paid,"amountMinor"),
        otherGross=other,salesTaxAll=tax,payroll=payroll,energy=recipe["energyPerBatchMinor"],inputBase=parts,
        proxyMargin=proxy*price//max(1,batches)-cost,paidMargin=total(paid,"amountMinor")//max(1,batches)-cost,
        accepted=accepted["tick"],receipt=last,cost=delivered["amountMinor"],
        firstUse=min(productive,default=None),followup=7000-last)
    for window, subset in [("before",[v for v in own if last-320<v["tick"]<=last]),
                           ("after",[v for v in own if last<v["tick"]<=last+320])]:
        result[window+"Output"] = total([v for v in subset if v["type"]=="ProductionCompleted" and v["itemId"]==item])
        result[window+"Gross"] = total(product_payments(subset,item),"amountMinor")
        result[window+"Cycles"] = len([v for v in subset if v["type"]==target])
    return result

def activity(actor):
    rows = [r for r in samples if int(r["actor_id"]) == actor]
    own = actor_events(actor)
    rejected = [e for e in own if e["type"]=="CommandRejected"]
    repeats = Counter(json.dumps(commands[e["commandId"]]["action"],sort_keys=True) for e in rejected)
    ends = [e["tick"] for e in own if e["type"]=="ProductionCompleted"]
    gaps = [(b-a-1,a+1,b-1) for a,b in zip(ends,ends[1:]+[7001])]
    gap,first,last = max(gaps)
    count = lambda name: len([e for e in own if e["type"]==name])
    return dict(actor=actor,observed=len(rows),maxPlants=max(int(r["enterprises"]) for r in rows),
        busy=sum(r["busy"]=="True" for r in rows),idleGoal=sum(r["goal"]=="Idle" for r in rows),
        longestIdleGoal=longest(r["goal"]=="Idle" for r in rows),longestFree=longest(r["busy"]=="False" for r in rows),
        produced=len(ends),sinceFirstMaxGap=gap,first=first,last=last,
        machineCyclesInGap=sum(first<=e["tick"]<=last and e["type"]=="EquipmentCycleCompleted" for e in own),
        routeCyclesInGap=sum(first<=e["tick"]<=last and e["type"]=="RouteCompleted" for e in own),
        accepted=count("CommandAccepted"),rejected=len(rejected),uniqueRejected=len(repeats),
        maxSameRejected=max(repeats.values(),default=0),reasons=json.dumps(Counter(e["reasonCode"] for e in rejected),sort_keys=True))

def walk(o, source, destination):
    # Канонический BFS по видимой сетке и точная сумма третей тика для профиля 1.8.
    xy = lambda p: (p["x"], p["z"])
    grid = o["map"]
    assert grid["movement"]["nominalSpeeds"] == {"runningRoad":10, "runningOffroad":8, "vehicleOffroad":8}
    blocked = set(map(xy,grid["blockedCells"]))
    roads = {xy(c["cell"]) for c in o["roads"]["cells"] if c["level"]>0}
    queue = [xy(source)]
    thirds = {queue[0]:0}
    for x,z in queue:
        if (x,z)==xy(destination): return (thirds[x,z]+2)//3
        for a,b in [(x+1,z),(x,z+1),(x-1,z),(x,z-1)]:
            if (a,b) in blocked or (a,b) in thirds or not (0<=a<grid["width"] and 0<=b<grid["height"]): continue
            thirds[a,b] = thirds[x,z] + (4 if (x,z) in roads and (a,b) in roads else 5)
            queue.append((a,b))
    raise ValueError("Нет пути")

def forecast(turn,row):
    # Повторный расчёт по тому участку, который действительно куплен позже.
    # Выбор кандидата из всех участков здесь не моделируется.
    actor, tick = row["actor"], row["decision"]
    o = turn["observation"]
    e, = o["enterprises"]
    plant, = [i["position"] for i in o["inventories"] if i["id"]==e["inputId"]]
    recipe, = [r for r in o["map"]["recipes"] if r["id"]==e["recipeId"]]
    part, = recipe["inputs"]
    item = part["itemId"]
    volumes = {i["id"]:i["unitVolume"] for i in o["map"]["items"]}
    raw = part["quantity"]*volumes[item]
    goods = recipe["outputQuantity"]*volumes[recipe["outputItem"]]
    own = actor_events(actor)
    site_order = next(v for v in own if v["type"]=="ResourcePurchased" and v["tick"]>=tick)
    x,z = map(int,site_order["reasonCode"].split(","))
    site, = [i for i in o["resources"] if i["position"]=={"x":x,"z":z}]
    assert site["itemId"]==item and site["purchasePriceMinor"]==site_order["amountMinor"]
    type_id, = [m["equipmentTypeId"] for m in o["fleet"]["models"] if m["id"]==row["model"]]
    level, = [t["levels"][0] for t in o["equipmentTypes"] if t["id"]==type_id]
    yield_q = next((p["quantity"] for p in level.get("outputByResource",[]) if p["itemId"]==item),level["cycleQuantity"])
    trips = owner = volume = 0
    history = []
    for c in commands.values():
        u = c["issuedAtTick"]
        if u>=tick or c["actorId"]["value"]!=actor or c["action"]["kind"]=="SetVoteChoice": continue
        if by_tick[u+1,actor]["goal"]!="SupplyProduction": continue
        history.append(c)
        action = c["action"]
        if action["kind"]!="Transfer": continue
        assert [h["action"]["kind"] for h in history]==["MoveTo","Harvest","MoveTo","Transfer"]
        assert action["destination"]==e["inputId"] and action["itemId"]==item
        done, = [v for v in own if v["type"]=="TransferCompleted" and v["commandId"]==c["commandId"]]
        owner += done["tick"]-history[0]["issuedAtTick"]
        volume += action["quantity"]*volumes[item]
        trips += 1
        history.clear()
    assert not history and trips>=3
    ceil = lambda q,n:(q+n-1)//n
    handle = lambda v:ceil(v,10)+1
    rules = o["economics"]["enterpriseSupply"]
    cap = min(rules["cartCapacity"],level["storageCapacity"])
    load = min(rules["cartCapacity"], row["demand"]*volumes[row["item"]])
    supply = ceil(owner*raw,volume)
    market = walk(o,plant,o["productionContent"]["terminal"])
    sale = ceil((2*market+handle(load)+o["map"]["tradeWindowTicks"])*goods,load)
    source = walk(o,plant,site["position"])
    haul = ceil((2*source+2*handle(cap))*raw,cap)
    extract = ceil(level["cycleTicks"]*part["quantity"],yield_q)
    wages = level["wageMinor"]*level["crewCapacity"]*extract
    horizon = rules["investmentHorizonTicks"]
    initial = site["stock"]-site["reserved"]
    reserve = lambda t: (initial + (t//site["regenerationTicks"])*site["regenerationQuantity"])//part["quantity"]
    interval = max(recipe["fullStaffTicks"],haul+sale,extract)
    active = min(horizon,reserve(horizon)*interval)
    before = active//max(recipe["fullStaffTicks"],supply+sale)
    after = active//interval
    gain = lambda m:after*(m-wages)-before*m
    capital = site_order["amountMinor"]+row["cost"]
    return dict(actor=actor,decision=tick,site=site_order["reasonCode"],siteBought=site_order["tick"],
        trips=trips,volume=volume,ownerTicks=owner,supply=supply,market=market,sale=sale,source=source,
        haul=haul,extraction=extract,wages=wages,horizon=horizon,active=active,before=before,after=after,
        stock=initial,regen=site["regenerationQuantity"],every=site["regenerationTicks"],perBatch=part["quantity"],
        availableInActive=reserve(active),proxyGain=gain(row["proxyMargin"]),paidGain=gain(row["paidMargin"]),
        capital=capital,linearPayback=ceil(active*capital,gain(row["proxyMargin"])))

assert (run / "export-complete.json").is_file()
events = read_lines("events.jsonl")
ledger = read_lines("ledger.jsonl")
commands = {r["command"]["commandId"]:r["command"] for r in read_lines("commands.jsonl")}
with (run / "agents.csv").open() as f:
    samples = list(csv.DictReader(f))
assert len(samples)==42000
table("activity",[activity(i) for i in range(1,7)])
with (Path(sys.argv[3]).open("rb") if len(sys.argv)>3 else gzip.open(run/"decisions.jsonl.gz","rb")) as stream:
    selected = list(pick(stream))
buys = [purchase(d) for d in selected]
assert {r["command"] for r in buys} == {k for k,c in commands.items() if c["action"]["kind"]=="BuyVehicle"}
assert len(buys) == len(read("fleet.json")["purchases"]) == 6
table("purchases",buys)
by_tick = {(int(r["tick"]),int(r["actor_id"])):r for r in samples}
estimates = [forecast(t,r) for t,r in zip(selected,buys) if r["model"].startswith("extractor")]
table("forecast",estimates)
assert estimates[1]["proxyGain"] == 193284 and estimates[1]["ownerTicks"]==854
settings = [json.loads(c["stateJson"])["settings"] for c in read("controllers.json")]
differences = {k:[s.get(k) for s in settings] for k in settings[0] if any(s.get(k)!=settings[0][k] for s in settings[1:])}
recipes = selected[0]["observation"]["map"]["recipes"]
summary = {"settingsDifferences":differences,"ingredients":{r["id"]:len(r["inputs"] or [1]) for r in recipes}}
with (run / "metrics.csv").open() as f:
    hashes = {int(r["tick"]):r["state_hash"] for r in csv.DictReader(f)}
for key in ["prefix","Off","Reserve","Equipment","Freight"]:
    doc = json.loads((out / ("decision-"+key+".json")).read_text())
    points = doc.get("amounts",[doc])
    summary[key] = {point["hashes"]["tick"]:point["hashes"]["world"]==hashes[point["hashes"]["tick"]] for point in points}
    if key!="Reserve": assert all(summary[key].values())
(out/"decision-check.json").write_text(json.dumps(summary,ensure_ascii=False,indent=2)+"\n")
# Повторное сравнение срезов после развилки. Три одинаковых мира не являются
# независимыми наблюдениями, а одинаковый результат требует и сверки всех команд.
read_branch = lambda name:json.loads((out / f"decision-{name}.json").read_text())
branches = [read_branch(k) for k in ("Off","Equipment","Freight","Reserve")]
assert read_branch("study")["ticks"] == 4480
assert all(not v for v in summary["Reserve"].values())
assert len({d["hashes"]["controllers"] for d in branches}) == 4
assert len({d["hashes"]["commands"] for d in branches[:3]}) == 1
assert branches[3]["hashes"]["commands"] != branches[0]["hashes"]["commands"]
assert len({d["traces"][0]["promptHash"] for d in branches[1:]})==1
assert all(d["amounts"]==branches[0]["amounts"] or all(
    {k:v for k,v in a.items() if k!="hashes"}=={k:v for k,v in b.items() if k!="hashes"}
    and a["hashes"]["commands"]==b["hashes"]["commands"]
    for a,b in zip(d["amounts"],branches[0]["amounts"],strict=True)) for d in branches[:3])
assert branches[1]["buys"][0]["linked"]==branches[1]["traces"][0]["decisionId"]
assert branches[2]["buys"][0]["linked"] is None and not branches[3]["buys"]
assert [e["stages"] for e in read_branch("progress")]==[["Recovery"],["Recovered"]]
assert [e["id"] for e in read_branch("options")["offered"]]==["Reserve","Equipment","Freight"]
print("M2 и D0 прошли сверку, 6 покупок и 4 ветви")
