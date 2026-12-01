#!/usr/bin/env python3
"""Compare the Godot window report with applied Core events and balances."""
import argparse
import collections
import json
from pathlib import Path


def verify(folder, ui=None):
    def read(name):
        return json.loads((folder / name).read_text(encoding="utf-8"))

    def rows(name):
        return [json.loads(line) for line in (folder / name).read_text(encoding="utf-8").splitlines()]

    summary = read("summary.json")
    assert summary["status"] == "succeeded"
    events = rows("events.jsonl")
    commands = {c["command"]["commandId"]: c for c in rows("commands.jsonl")}
    assert {c["authenticatedActor"]["value"] for c in commands.values()} == {2, 3}
    changes = [e for e in events if e["type"] == "TradeNegotiationChanged"]
    assert [(e["negotiation"]["status"], e["negotiation"]["current"]["version"]) for e in changes] == [
        ("Proposed", 1), ("Proposed", 2), ("Accepted", 2)]
    request, counter, accepted = changes
    for event, actor, action, version in (
            (request, 2, "ProposeTrade", 0), (counter, 3, "CounterTrade", 1), (accepted, 2, "AcceptTrade", 2)):
        command = commands[event["commandId"]]
        assert event["actorId"]["value"] == command["authenticatedActor"]["value"] == actor
        assert command["command"]["action"]["kind"] == action
        assert command["command"]["action"]["negotiationVersion"] == version
    assert all(c["command"]["action"]["kind"] != "CreateBuyOffer" or c["submittedAtTick"] >= accepted["tick"]
               for c in commands.values())
    assert all(e["type"] != "TradeNegotiationChanged" for e in rows("public-events.jsonl"))

    thread, = read("negotiations.json")
    contract, = read("delivery.json")["contracts"]
    terms = thread["current"]["terms"]
    assert thread["contractId"] == contract["id"] and contract["negotiationId"] == thread["id"]
    assert contract["deadlineTick"] == accepted["tick"] + terms["fulfillmentTicks"]
    quantity, price, paid = contract["deliveredQuantity"], contract["unitPriceMinor"], contract["paidMinor"]
    assert (terms["quantity"], terms["unitPriceMinor"]) == (quantity, price) == (8, 360)
    assert thread["revisions"][0]["terms"]["unitPriceMinor"] == 300
    assert contract["status"] == "Fulfilled" and paid == quantity * price == 2880

    receipts = [e for e in events if e["type"] == "DeliveryReceived" and e["entityId"] == contract["id"]]
    move, = [e for e in events if e["type"] == "MovementStarted" and e["actorId"]["value"] == 3]
    arrival, = [e for e in events if e["type"] == "MovementArrived" and e["commandId"] == move["commandId"]]
    harvest, = [e for e in events if e["type"] == "HarvestCompleted" and e["actorId"]["value"] == 3]
    assert accepted["tick"] < harvest["tick"] < move["tick"] < arrival["tick"] <= receipts[0]["tick"]
    assert harvest["quantity"] == quantity and commands[move["commandId"]]["command"]["action"]["target"] == contract["position"]
    assert sum(e["quantity"] for e in receipts) == quantity and sum(e["amountMinor"] for e in receipts) == paid
    assert receipts[-1]["tick"] == contract["closedTick"] <= contract["deadlineTick"]
    assert all(commands[e["commandId"]]["command"]["action"]["contractId"] == contract["id"] for e in receipts)
    ledger = rows("ledger.jsonl")
    state = read("final-state.json")
    supplier = next(p for p in state["participants"] if p["id"]["value"] == 3)
    payments = [l for l in ledger if l["reason"] == "DeliveryPayment"]
    assert sum(l["amountMinor"] for l in payments) == paid
    assert all(l["debitAccount"] == contract["escrowAccount"] and l["creditAccount"] == supplier["accountId"] for l in payments)
    money = next(a["balanceMinor"] for a in state["accounts"] if a["id"] == supplier["accountId"])
    initial = next(a["cashMinor"] for a in read("scenario.json")["participants"] if a["id"] == 3)
    assert money - initial == paid
    production = [e for e in events if e["type"] == "ProductionCompleted" and e["actorId"]["value"] == 2]
    flour = sum(e["quantity"] for e in production if e["itemId"] == "flour")
    grain = next(f for f in state["flows"] if f["itemId"] == "grain")
    target = next(i for i in state["inventories"] if i["id"] == contract["destinationInventory"])
    assert sum(s["quantity"] for s in target["stock"] if s["itemId"] == "grain") + grain["recipeInput"] == quantity
    assert flour == 8 and production[0]["tick"] >= receipts[0]["tick"]

    if ui is not None:
        display = json.loads(ui.read_text(encoding="utf-8"))
        assert display["stateHash"] == summary["stateHash"] and display["tick"] == summary["tick"]
        lines = display["lines"]
        assert [line["sequence"] for line in lines] == [
            event["sequence"] for event in (request, counter, accepted, move, receipts[-1], production[0])]
        assert all(version in line["heading"] for line, version in zip(lines, ("v1", "v2", "v2")))
        assert any(p in lines[0]["text"] for p in ("3,00", "3.00"))
        assert all(any(p in line["text"] for p in ("3,60", "3.60")) for line in lines[1:3])
        assert all("× 8" in line["text"] for line in lines[:5])
        assert f"t{contract['deadlineTick']}" in lines[2]["text"]
        assert any(status in lines[3]["heading"] for status in ("В пути", "In transit"))
        assert "8 / 8" in display["statusText"] and any(p in display["statusText"] for p in ("28,80", "28.80"))
        assert any(output in display["productionText"] for output in (f"Мука × {flour}", f"Flour × {flour}"))

    model_decisions = collections.Counter()
    for row in rows("model-decisions.jsonl"):
        trace = row.get("trace", row)
        model_decisions[(trace.get("resolution", ""), trace.get("reasonCode", ""))] += 1
    return dict(seed=read("scenario.json")["seed"], acceptedVersion=thread["current"]["version"],
                unitPriceMinor=price, delivered=quantity, paidMinor=paid, requestTick=request["tick"],
                counterTick=counter["tick"], acceptedTick=accepted["tick"], departedTick=move["tick"],
                deliveredTick=receipts[-1]["tick"], flourProduced=flour, stateHash=summary["stateHash"],
                windowCompared=ui is not None,
                modelDecisions=[dict(resolution=k[0], reason=k[1], count=v) for k, v in sorted(model_decisions.items())])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("export", type=Path)
    parser.add_argument("--godot-report", type=Path)
    args = parser.parse_args()
    print(json.dumps(verify(args.export, args.godot_report), ensure_ascii=False, indent=2))
