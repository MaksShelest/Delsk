"""Агрегирует проверенные журналы шести миров E3 без загрузки полных лент в память."""
import argparse
from collections import Counter, defaultdict
import csv
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[3] / "scripts"))
from full_economy_metrics import (CAPEX_REASONS, FINANCIAL_REASONS, OPERATING_REASONS,
                                  REVENUE_REASONS, identity, rows)


STARTER_INDUSTRIES = {"food", "woodworking", "dairy", "materials"}
LEVEL_XP = {2: 600, 3: 3000, 4: 12000, 5: 40000}
PAID = {"CapitalSaleSettled", "DeliveryReceived", "ProvincialOutputPurchased"}
START_WORK = {"MovementStarted": "travel", "HarvestStarted": "harvest",
              "PersonalEquipmentHarvestStarted": "harvest", "TransferStarted": "handling"}
END_WORK = {"MovementArrived", "MovementCancelled", "HarvestCompleted", "HarvestCancelled",
            "PersonalEquipmentHarvestCompleted", "TransferCompleted", "TransferStopped", "TransferCancelled"}
DEVELOPMENT = {"BuildProduction", "ExpandEnterprise", "DevelopEnterprise", "ReleaseExpansion",
               "BuyExtraction", "BuyStrategicEquipment", "BuyStrategicTransport", "TransportExtraction",
               "BuyLogistics", "ModernizeWorkshop", "OutfitWorkshop", "CollectProvincialSupply"}
SUPPLY = {"BuyInputs", "BuyImport", "SupplyProduction", "CollectPurchase", "StartExtraction"}
SALES = {"SellCarried", "SellOutput", "SellStoredOutput", "SellProvincialOutput", "StageOutputAtExchange",
         "DeliverContract", "SellToParticipant", "HarvestForSale", "SaveForInvestment", "RecoverCash"}
METRICS = ("output", "paidOutput", "salesMinor", "operatingMinor", "capexMinor", "grantsMinor",
           "wagesMinor", "meanEmployment", "workshopUseBp", "maxLevel", "xp", "firstII",
           "vehiclePurchases", "equipmentUnits", "logisticsTrips", "penaltyMinor", "noCashTicks",
           "lowReserveTicks", "productionPaidMinor", "rawPaidUnits", "ownerHarvestTicks",
           "ownerTravelTicks", "ownerSupplyTicks", "ownerDevelopmentTicks", "ownerSalesTicks")


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def first(row, key, tick):
    row.setdefault(key, tick)


def ledger_category(reason):
    if reason in CAPEX_REASONS:
        return "capexMinor"
    if reason in {"ProvincialParcelGrant", "ProvincialConstructionGrant", "ProvincialOperatingReserve"}:
        return "grantsMinor"
    if reason in REVENUE_REASONS:
        return "otherOperatingRevenueMinor" if reason in {
            "RoadRevenue", "RoadOrderReward", "QuestReward", "IndustryQuestReward"
        } else "salesMinor"
    if reason == "ServicePayment":
        return "otherOperatingRevenueMinor"
    if reason.endswith("Wages") or reason == "Wages":
        return "wagesMinor"
    if reason == "ImportPurchase":
        return "importsMinor"
    if reason in OPERATING_REASONS or reason in {"PickupFine", "DeliveryFine"}:
        return "otherOperatingCostMinor"
    if reason in FINANCIAL_REASONS or any(text in reason for text in ("Funding", "Escrow", "Refund")):
        return None
    return "unclassified:" + reason


def capture(run, summary, diagnostics):
    scenario = read(run / "scenario.json")
    state = read(run / "final-state.json")
    profile = read(run / "economy-profile.json")
    manifest = read(run / "manifest.json")
    interventions = read(run / "research-modifications.json")
    continuation = manifest["researchElectionContinuation"]
    if (manifest["researchModified"] or not manifest["cleanComparisonEligible"]
            or len(interventions) != int(continuation is not None)
            or any(e["kind"] != "ContinueAfterElectionVictory" or e["tick"] != continuation for e in interventions)):
        raise ValueError(f"{run}: незапланированное исследовательское вмешательство в мир")
    actors = {identity(z["id"]): identity(z["accountId"]) for z in state["participants"]}
    account_owner = {account: actor for actor, account in actors.items()}
    for key in ("marketAllocations", "deliveryContracts"):
        for payment in state[key]:
            account_owner[identity(payment["escrowAccount"])] = identity(payment.get("buyer"))
            if key == "deliveryContracts":
                account_owner[identity(payment["bondAccount"])] = identity(payment["supplier"])
    for order in read(run / "services.json").get("orders", []):
        account_owner[identity(order["escrowAccount"])] = identity(order["customer"])
    output_items = {r["outputItem"] for r in scenario["recipes"]}
    if output_items & {node["itemId"] for node in scenario["resourceNodes"]}:
        raise ValueError("Для атрибуции оплаченного выпуска требуется отдельное происхождение товара")
    production_types = {b["id"] for b in scenario["buildingTypes"] if b["kind"] == "Production"}
    series = defaultdict(Counter)
    earliest = defaultdict(dict)
    events_by_actor = defaultdict(Counter)
    buildings = {}
    logistics = defaultdict(list)
    fleet = defaultdict(dict)
    financial_gates = defaultdict(Counter)
    capital_levels = defaultdict(dict)
    cash_balance = {identity(p["id"]): p["cashMinor"] for p in scenario["participants"]}
    sputnik = next(m for m in scenario["economy"]["fleet"]["models"] if m["id"] == "sputnik20")
    sputnik_threshold = sputnik["priceMinor"] + profile["npc"]["cashReserveMinor"]
    imports = defaultdict(Counter)
    activity = {}
    activity_spans = []
    options = defaultdict(Counter)
    command_actions = {}
    transfers = {}
    equipment_storage = {identity(e["storageId"]): identity(e["id"]) for e in state["equipment"]}
    production_inputs = {identity(e["inputId"]) for e in state["enterprises"]}
    experience_by_industry = defaultdict(Counter)
    for turn in rows(run, "decisions.jsonl"):
        goal = turn["decision"]["goal"]
        for command, action in zip(turn["commandIds"], turn["decision"]["actions"]):
            command_actions[command] = goal
            if action["kind"] == "Transfer" and identity(action["source"]) in equipment_storage:
                transfers[command] = equipment_storage[identity(action["source"])], identity(action["destination"])
        o = turn["observation"]
        actor = identity(turn["actor"])
        spendable = o["account"]["availableMinor"]
        gates = financial_gates[actor]
        gates["observations"] += 1
        gates["maxAvailableMinor"] = max(gates["maxAvailableMinor"], spendable)
        if spendable >= sputnik_threshold:
            gates["sputnikBalancePlusStaticReserve"] += 1
            first(earliest[actor], "sputnikBalancePlusStaticReserve", turn["tick"])
        if spendable >= 48000 and o.get("fleet") and o["enterprises"]:
            gates["e2DiscountCashAndReserve"] += 1
            first(earliest[actor], "e2DiscountCashAndReserve", turn["tick"])
            owned_destinations = any(b["kind"] in {"Shop", "Warehouse"} for b in o["buildings"])
            own_contracts = any(c.get("closedTick") is None and identity(c["supplier"]) == actor
                                and c["unprovidedQuantity"] > 0 for c in o["ownDeliveryContracts"])
            if not owned_destinations and not own_contracts:
                gates["e2DiscountButNoOwnedDestinationOrContract"] += 1
            elif any(s["modelId"] == "sputnik20" for s in o["fleet"]["stock"]):
                gates["e2DiscountAndListingAndPossibleRoute"] += 1
        if not o.get("development") or not o["enterprises"]:
            continue
        reserve = profile["npc"]["cashReserveMinor"]
        development = o["development"]
        every_plot = {tuple(p["position"].values()): p for p in o["plots"]}
        for b in o["buildings"]:
            if b["kind"] != "Production" or b["level"] >= 5:
                continue
            industry = b["typeId"]
            level = b["level"] + 1
            spec = next(t for t in o["buildingTypes"] if t["id"] == industry)
            tier = next(t for t in spec["levels"] if t["level"] == level)
            threshold = development["rules"].get("starterExpansionXp", 0) if level == 2 and industry in STARTER_INDUSTRIES else 0
            threshold = threshold or LEVEL_XP[level]
            xp = next(x for x in development["experience"] if x["industry"] == industry)
            total = sum(xp.get(k, 0) for k in ("productionXp", "questXp", "researchXp"))
            box = next(i for i in o["inventories"] if i["id"] == b["inputId"])
            stock = {s["itemId"]: s["quantity"] - s["reserved"] for s in box["stock"]}
            land = all(identity(every_plot[tuple(c.values())].get("ownerId")) == actor for c in b["footprint"])
            own_contour = next((claim for claim in development["buildings"] if claim["id"] == identity(b["id"])), None)
            if own_contour:
                land = all(identity(every_plot.get(tuple(c.values()), {}).get("ownerId")) == actor for c in own_contour["contour"])
            missing_stock = any(stock.get(m["itemId"], 0) < m["quantity"] for m in tier["materials"])
            if level != 2:
                continue
            gates["firstTierObservations"] += 1
            funded = spendable >= tier["priceMinor"] + reserve
            if total >= threshold:
                gates["xpReady"] += 1
                first(earliest[actor], "xpReady", turn["tick"])
            if funded:
                gates["baseCapexAndReserveReady"] += 1
                first(earliest[actor], "baseCapexAndReserveReady", turn["tick"])
            if total >= threshold and funded:
                gates["xpAndBaseCapexReady"] += 1
                first(earliest[actor], "xpAndBaseCapexReady", turn["tick"])
                if land and not missing_stock:
                    gates["xpLandStockAndBaseCapexReady"] += 1
            if land:
                gates["wholeContourOwned"] += 1
            if not missing_stock:
                gates["materialsInInputReady"] += 1
            if o["account"]["reservedMinor"] > 0:
                gates["cashHeld"] += 1
            if o.get("personalAccount", {}).get("debtMinor", 0) > 0:
                gates["debtAtObservation"] += 1
    for event in rows(run, "candidate-trace.jsonl"):
        actor = identity(event["actor"])
        if event["stage"] not in {"InvestmentQuote", "InvestmentPrerequisite", "NotGenerated", "Filtered", "Preferred", "Outranked"}:
            continue
        goal = event["goal"]
        if goal in DEVELOPMENT or goal in {"SaveForInvestment", "OperateExtraction", "AutomateExtraction"}:
            options[actor][f"{event['stage']}/{goal}/{event['reason']}"] += 1

    # Это консервативная атрибуция расхода по назначению. Покупки, в которых
    # журнал не различает будущую стройку и текущий расход, показаны отдельно.
    allocations = {identity(p["id"]): identity(p["seller"]) for p in state["marketAllocations"]}
    for event in rows(run, "events.jsonl"):
        actor = identity(event["actorId"])
        if event["type"] == "PurchaseCollected":
            actor = allocations[identity(event["entityId"])]
        if actor not in actors:
            continue
        tick, kind, eid = event["tick"], event["type"], identity(event["entityId"])
        quantity, amount, item = event["quantity"], event["amountMinor"], event["itemId"]
        bucket = series[tick, actor]
        command = event["commandId"]
        events_by_actor[actor][kind] += 1
        if kind in START_WORK and command:
            activity[command] = (tick, actor, START_WORK[kind], command_actions.get(command, ""))
        if kind in END_WORK and command in activity:
            activity_spans.append((*activity.pop(command), tick))
        if kind == "ProductionCompleted":
            bucket["output"] += quantity
        if kind in PAID | {"PurchaseCollected"} and quantity > 0 and amount > 0:
            first(earliest[actor], "firstPaid", tick)
            if item in output_items:
                first(earliest[actor], "firstPaidOutput", tick)
                bucket["paidOutput"] += quantity
                bucket["productionPaidMinor"] += amount
            else:
                bucket["rawPaidUnits"] += quantity
        if kind == "EnergyPaid":
            bucket["workshopAdvanceEnergyEvents"] += 1
        if kind == "BuildingConstructed" and event["reasonCode"] in production_types:
            buildings[eid] = dict(actor=actor, industry=event["reasonCode"], first=tick, ii=None)
            first(earliest[actor], "firstEnterprise", tick)
            bucket["built"] += 1
        if kind == "BuildingUpgraded" and eid in buildings:
            level = int(event["reasonCode"])
            buildings[eid][str(level)] = tick
            bucket["maxLevel"] = max(bucket["maxLevel"], level)
            if level == 2:
                buildings[eid]["ii"] = tick
                first(earliest[actor], "firstII", tick)
                bucket["levelII"] += 1
        if kind == "ImportPurchased":
            goal = command_actions.get(command, "")
            if goal in DEVELOPMENT:
                bucket["importCapexMinor"] += amount
            else:
                bucket["unallocatedImportMinor"] += amount
            imports[actor][item] += quantity
        if kind == "EquipmentPlaced":
            first(fleet[actor].setdefault(eid, {}), "firstDeployment", tick)
        if kind == "TransferCompleted" and command in transfers:
            equipment, destination = transfers[command]
            record = fleet[actor].setdefault(equipment, {})
            first(record, "firstStockRemoved", tick)
            record["removedUnits"] = record.get("removedUnits", 0) + quantity
            if destination in production_inputs:
                record["deliveredDirectlyToProduction"] = record.get("deliveredDirectlyToProduction", 0) + quantity
        if kind in {"WagesPaid", "EquipmentTravelWagesPaid"} and eid in equipment_storage.values():
            record = fleet[actor].setdefault(eid, {})
            record["machineWagesMinor"] = record.get("machineWagesMinor", 0) + amount
        if kind in {"EquipmentCycleCompleted", "PersonalEquipmentHarvestCompleted"}:
            bucket["equipmentUnits"] += quantity
            record = fleet[actor].setdefault(eid, {})
            first(record, "firstUsefulTick", tick)
            record["extractedUnits"] = record.get("extractedUnits", 0) + quantity
        if kind == "VehiclePurchased":
            bucket["vehiclePurchases"] += 1
            record = fleet[actor].setdefault(eid, {})
            record.update(model=item, purchaseTick=tick, purchaseMinor=amount)
            first(earliest[actor], "firstVehicle", tick)
        if kind == "VehicleAssigned":
            fleet[actor].setdefault(eid, {})["assignedTick"] = tick
        if kind == "LogisticsTripCompleted":
            bucket["logisticsTrips"] += 1
            bucket["logisticsUnits"] += quantity
            logistics[actor].append(dict(firstCompletedTick=tick, item=item, units=quantity, wagesMinor=amount))
            first(earliest[actor], "firstLogisticsTrip", tick)
        if kind in {"DeliveryExpired", "ServiceOverdue", "MarketPickupExpired", "PickupFinePaid", "DeliveryFinePaid"}:
            bucket["overdue"] += 1
        if kind == "BillingPenaltyAccrued":
            bucket["penaltyMinor"] += amount
        if kind == "CommandRejected":
            events_by_actor[actor]["Rejected/" + event["reasonCode"]] += 1

    for start, actor, work, goal, end in [*activity_spans, *((*span, state["tick"]) for span in activity.values())]:
        for tick in range(start, end):
            bucket = series[tick, actor]
            bucket[{"travel": "ownerTravelTicks", "harvest": "ownerHarvestTicks",
                    "handling": "ownerHandlingTicks"}[work]] += 1
            if goal in DEVELOPMENT:
                bucket["ownerDevelopmentTicks"] += 1
            elif goal in SUPPLY:
                bucket["ownerSupplyTicks"] += 1
            elif goal in SALES:
                bucket["ownerSalesTicks"] += 1

    demand = read(run / "capital-demand.json")
    demand_periods = [{ "tick": p["tick"], "fundedIndustrialUnits": sum(g["demandQuantity"] for g in p["goods"]
                            if g["itemId"] in output_items), "monetaryBudgetMinor": p["monetaryBudgetMinor"]}
                      for p in demand["periods"]]
    released = [dict(published=o["createdTick"], expires=o["expiresAtTick"], units=o["releasedQuantity"])
                for o in demand["orders"] if o["definition"]["itemId"] in output_items]

    for record in rows(run, "ledger.jsonl"):
        reason = record["reason"].split(":")[0]
        amount, tick = record["amountMinor"], record["tick"]
        debit, credit = identity(record["debitAccount"]), identity(record["creditAccount"])
        payer, recipient = account_owner.get(debit), account_owner.get(credit)
        for actor, direction in ((payer, -1), (recipient, 1)):
            if actor in actors and actors[actor] == (debit if direction == -1 else credit):
                cash_balance[actor] += direction * amount
        metric = ledger_category(reason)
        if metric is None:
            continue
        if metric in {"salesMinor", "otherOperatingRevenueMinor", "grantsMinor"}:
            if recipient in actors:
                series[tick, recipient][metric] += amount
            if reason in {"PickupPayment", "DeliveryPayment", "ServicePayment"} and payer in actors:
                series[tick, payer]["otherOperatingCostMinor"] += amount
        elif payer in actors:
            series[tick, payer][metric] += amount

    for grant in read(run / "development.json")["grants"]:
        series[grant["tick"], grant["owner"]]["xp"] += grant["xp"]
        experience_by_industry[grant["owner"]][grant["industry"]] += grant["xp"]
    for row in rows(run, "economy-samples.jsonl"):
        for sample in row["participants"]:
            capital_levels[sample["actor"]][row["tick"]] = sample["capitalMinor"]

    with (run / "agents.csv").open(encoding="utf8", newline="") as stream:
        for row in csv.DictReader(stream):
            actor, tick = int(row["actor_id"]), int(row["tick"])
            bucket = series[tick, actor]
            bucket["employmentTicks"] += int(row["headcount"])
            bucket["busyTicks"] += row["busy"] == "True"
            cash = int(row["cash_minor"])
            bucket["cashSample"] = cash
            bucket["noCashTicks"] += cash == 0
            bucket["lowReserveTicks"] += cash < profile["npc"]["cashReserveMinor"]
            bucket["stoppedCashTicks"] += cash < profile["npc"]["cashReserveMinor"] and row["goal"] in {"Idle", "PreserveCash", "Wait"}
            bucket["workshopPossibleTicks"] += sum(
                1 for b in buildings.values() if b["actor"] == actor and b["first"] <= tick
            )
    final_accounts = {identity(a["id"]): a for a in state["accounts"]}
    for actor, account in actors.items():
        if cash_balance[actor] != final_accounts[account]["balanceMinor"]:
            raise ValueError(f"{run}: бухгалтерская сверка участника {actor}")
    invoice = {row["actor"]: row["personal"] for row in read(run / "personal-accounts.json")}
    cutoff = state["elections"].get("sandboxStartedAtTick") or state["tick"]
    return dict(run=run, actors=actors, human=manifest["newGame"]["humanActorId"], profile=profile,
                summary=summary, diagnostics=diagnostics, manifest=manifest, cutoff=cutoff, series=series,
                earliest=earliest, events=events_by_actor, buildings=buildings, fleet=fleet, logistics=logistics,
                investmentQuotes=options, financialGates=financial_gates, capital=capital_levels,
                initialCash={identity(row["id"]): row["cashMinor"] for row in scenario["participants"]},
                invoices=invoice, accounts={a: final_accounts[i] for a, i in actors.items()},
                imports=imports, experienceByIndustry=experience_by_industry, demandPeriods=demand_periods, releasedOrders=released, traceIndex=read(run / "candidate-trace-index.json"))


def aggregate(data, start, end, npc_only=False):
    totals = Counter()
    people = [a for a in data["actors"] if not npc_only or a != data["human"]]
    result = {}
    ticks = max(0, end - max(1, start) + 1)
    for actor in people:
        counters = Counter()
        for tick in range(start, end + 1):
            values = data["series"].get((tick, actor), {})
            counters.update({k: v for k, v in values.items() if k not in {"cashSample", "maxLevel"}})
            counters["maxLevel"] = max(counters["maxLevel"], values.get("maxLevel", 0), int(bool(counters["built"])))
        counters["capexMinor"] += counters["importCapexMinor"]
        counters["operatingMinor"] = (counters["salesMinor"] + counters["otherOperatingRevenueMinor"]
                                      - counters["wagesMinor"] - counters["otherOperatingCostMinor"]
                                      - counters["unallocatedImportMinor"])
        totals.update({k: v for k, v in counters.items() if k != "maxLevel"})
        totals["maxLevel"] = max(totals["maxLevel"], counters["maxLevel"])
        result[str(actor)] = finish(counters, ticks)
    market = dict(fundedIndustrialUnits=sum(p["fundedIndustrialUnits"] for p in data["demandPeriods"] if start <= p["tick"] <= end),
                  releasedIndustrialUnits=sum(o["units"] for o in data["releasedOrders"] if start <= o["expires"] <= end),
                  monetaryBudgetMinor=sum(p["monetaryBudgetMinor"] for p in data["demandPeriods"] if start <= p["tick"] <= end))
    return dict(totals=finish(totals, ticks), actors=result, capitalMarket=market)


def finish(counters, ticks):
    for key in METRICS:
        if key not in {"meanEmployment", "workshopUseBp", "firstII"}:
            counters.setdefault(key, 0)
    return dict(counters, meanEmployment=round(counters["employmentTicks"] / ticks, 4) if ticks else None,
                energyPaidTicks=counters["workshopAdvanceEnergyEvents"], duration=ticks)


def production_audit(data):
    diagnostics = data["diagnostics"]
    actors = {}
    for a in data["actors"]:
        workshop = [u for u in diagnostics["units"] if u["actor"] == a and u["kind"] == "workshop"]
        reasons = Counter()
        for unit in workshop:
            reasons.update(unit["ticksByReason"])
        ticks = sum(reasons.values())
        advanced = sum(u["advancedTicks"] for u in workshop)
        actors[str(a)] = dict(workshopTicks=ticks, advancedTicks=advanced,
                              useBasisPoints=round(advanced * 10000 / ticks) if ticks else None,
                              idleReasons=reasons,
                              expansionQuotes=[q["quote"] for q in diagnostics["expansionQuotes"] if q["actor"] == a])
    return actors


def describe(arm, seed, data, horizon):
    cutoff = data["cutoff"]
    summary = data["summary"]
    final = aggregate(data, 0, horizon)
    npc = aggregate(data, 0, horizon, npc_only=True)["totals"]
    for key in METRICS:
        if key != "firstII":
            npc.setdefault(key, 0)
    production = production_audit(data)
    for actor, row in final["actors"].items():
        a = int(actor)
        row.update(earliest=data["earliest"][a], experienceByIndustry=data["experienceByIndustry"][a], gates=data["financialGates"][a], events=data["events"][a],
                   decisionReasons=dict(data["investmentQuotes"][a].most_common(35)), capital=data["capital"][a][horizon],
                   capitalChangeMinor=data["capital"][a][horizon] - data["capital"][a].get(0, data["initialCash"][a]),
                   account=data["accounts"][a], endRoadDebtMinor=data["invoices"][a]["debtMinor"],
                   endAccrualMinor=data["invoices"][a]["accruedMinor"], vehicles=data["fleet"][a],
                   logistics=data["logistics"][a], importedUnits=data["imports"][a], production=production[actor])
        samples = [v["cashSample"] for (t, owner), v in data["series"].items() if owner == a and "cashSample" in v]
        row.update(minimumCashMinor=min(samples), maximumCashMinor=max(samples))
        row["firstII"] = data["earliest"][a].get("firstII")
        if row["firstII"] is None:
            row["levelIICensoredAt"] = horizon
    npc_prod = [v for a, v in production.items() if int(a) != data["human"]]
    npc["workshopUseBp"] = round(10000 * sum(r["advancedTicks"] for r in npc_prod) /
                                 max(1, sum(r["workshopTicks"] for r in npc_prod)))
    npc["firstII"] = min((b["ii"] for b in data["buildings"].values()
                          if b["ii"] is not None and b["actor"] != data["human"]), default=None)
    npc["enterpriseCount"] = sum(b["actor"] != data["human"] for b in data["buildings"].values())
    npc["enterprisesReachingII"] = sum(b["ii"] is not None and b["actor"] != data["human"] for b in data["buildings"].values())
    return dict(arm=arm, seed=seed, horizon=horizon, stateHash=summary["stateHash"],
                controllerStateHash=summary["controllerStateHash"], manifestCommit=data["manifest"]["commit"],
                profile=data["manifest"]["economyProfileId"], wageMinor=data["profile"]["npc"]["baseWageMinor"],
                competitiveThrough=cutoff, firstVictoryTick=(summary["elections"].get("firstVictory") or {}).get("tick"),
                full=final, npc=npc, enterprises=data["buildings"], traceIndex=data["traceIndex"],
                competitive=aggregate(data, 0, cutoff), sandbox=aggregate(data, cutoff + 1, horizon),
                observedWorldPhases=data["diagnostics"]["phases"])


def differences(a, b):
    return {k: round(b.get(k, 0) - a.get(k, 0), 4) for k in METRICS if k != "firstII"
            and k in a and k in b and a[k] is not None and b[k] is not None}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("--horizon", type=int, default=10000)
    parser.add_argument("--partial", action="store_true")
    args = parser.parse_args()
    worlds, descriptions, inputs = {}, {}, {}
    for arm in "ABC":
        paths = sorted((args.root / arm).glob("**/e3-*/series.json"))
        if not paths and not args.partial:
            raise ValueError(f"Нет данных для плеча {arm}")
        for source in paths:
            series = read(source)
            provenance = {k: series.get(k) for k in ("commit", "commitVerified", "commitDirty", "binaries", "inputs")}
            if arm in inputs and inputs[arm] != provenance:
                raise ValueError(f"Непарные входы плеча {arm}")
            inputs[arm] = provenance
            for job in series["jobs"]:
                failure = job.get("diagnostics", {}).get(str(job["attempt"]), {})
                recoverable = (job["status"] == "failed" and failure.get("kind") == "export"
                               and failure.get("code") == "TypeError"
                               and failure.get("message") == "'NoneType' object is not subscriptable"
                               and failure.get("lastSuccessfulAction") == "artifacts-exported")
                if job["status"] != "succeeded" and not recoverable:
                    if args.partial:
                        continue
                    raise ValueError(f"{job['id']}: {job['status']}")
                run = source.parent.parent / job["result"]
                summary = read(run / "summary.json")
                diagnostics = read(run / "economy-diagnostics.json")
                if (summary["status"] != "succeeded" or diagnostics["status"] != "succeeded"
                        or summary["tick"] != args.horizon or diagnostics["observedTicks"] != args.horizon
                        or diagnostics["stateHash"] != summary["stateHash"]):
                    raise ValueError(f"{run}: несопоставимый или неполный прогон")
                if recoverable:
                    from research_metrics import measure
                    receipt = read(run / "export-complete.json")
                    if (not receipt["complete"] or receipt["tick"] != args.horizon
                            or receipt["controllerDecisionTurns"] != summary["controllerDecisionTurns"]
                            or not (run / receipt["controllerHistory"]).is_file()):
                        raise ValueError(f"{run}: неполный экспорт после сбоя сводки")
                    recomputed = measure(run)
                    if recomputed["stateHash"] != summary["stateHash"] or recomputed["ticks"] != args.horizon:
                        raise ValueError(f"{run}: повторный расчёт сводки не подтвердил мир")
                key = arm, job["seed"]
                if key in worlds:
                    raise ValueError(f"Повтор результата для {key}")
                worlds[key] = capture(run, summary, diagnostics)
                descriptions[key] = describe(*key, worlds[key], args.horizon)
                if recoverable:
                    descriptions[key]["recoveredExport"] = {
                        "queueStatus": job["status"], "attempt": job["attempt"], "diagnostic": failure,
                        "receipt": receipt, "recomputedOperatingCashProfitMinor": recomputed["operatingCashProfitMinor"],
                    }
    expected = {(arm, seed) for arm in "ABC" for seed in (100, 101)}
    if not args.partial and set(worlds) != expected:
        raise ValueError("Требуются ровно шесть полных результатов для seeds 100 и 101")
    if not args.partial:
        comparable = {arm: {k: v for k, v in p["inputs"].items()
                            if not k.endswith(("ordinary.json", "economy.json"))} for arm, p in inputs.items()}
        if (comparable["A"] != comparable["B"] or comparable["A"] != comparable["C"]
                or inputs["A"]["binaries"] != inputs["B"]["binaries"] or inputs["A"]["binaries"] != inputs["C"]["binaries"]
                or inputs["A"]["inputs"]["inputs/arm-0/economy.json"] != inputs["C"]["inputs"]["inputs/arm-0/economy.json"]
                or inputs["A"]["inputs"]["inputs/arm-0/ordinary.json"] != inputs["B"]["inputs"]["inputs/arm-0/ordinary.json"]):
            raise ValueError("Различаются входы вне объявленных экономических плеч")
        for (arm, seed), data in worlds.items():
            manifest = data["manifest"]
            if (manifest["seed"] != seed or manifest["npcCount"] != 4 or manifest["difficulty"] != "Medium"
                    or manifest["mapId"] != "compact_valley_i6c8c"
                    or set(data["initialCash"].values()) != {20000}
                    or data["profile"]["npc"]["baseWageMinor"] != (10 if arm == "B" else 15)):
                raise ValueError(f"{arm}/{seed}: нарушены параметры обычного старта")
    paired = []
    for arm in "BC":
        for seed in (100, 101):
            if ("A", seed) not in worlds or (arm, seed) not in worlds:
                continue
            left, right = worlds["A", seed], worlds[arm, seed]
            cutoff = min(left["cutoff"], right["cutoff"])
            common_a = aggregate(left, 0, cutoff, npc_only=True)["totals"]
            common_b = aggregate(right, 0, cutoff, npc_only=True)["totals"]
            paired.append(dict(contrast=arm + "-A", seed=seed, commonCompetitiveThrough=cutoff,
                               commonA=common_a, commonB=common_b, commonDifference=differences(common_a, common_b),
                               fullDifference=differences(descriptions["A", seed]["npc"], descriptions[arm, seed]["npc"])))
    print(json.dumps(dict(inputs=inputs, worlds=list(descriptions.values()), paired=paired),
                     ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
