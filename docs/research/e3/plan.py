"""Печатает план одного из трёх изолированных плеч E3."""
import argparse
import json
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("arm", choices=("A", "B", "C"))
    parser.add_argument("--smoke", action="store_true")
    args = parser.parse_args()
    base = Path(__file__).resolve().parents[1] / "e1" / "production-pilot.json"
    plan = json.loads(base.read_text(encoding="utf-8"))
    plan.pop("science")
    factors = {
        "A": [],
        "B": [{"path": "world.rebalance", "values": ["wage-10"]}],
        "C": [{"path": "npc.productionPolicy", "values": ["strategic-medium-v1"]}],
    }
    plan.update(id="e3-" + args.arm.lower(), title="E3 · " + args.arm, ticks=10000,
                factors=factors[args.arm], checkpointInterval=1000, timeoutSeconds=12000,
                candidateTrace={"from": 1, "to": 10000})
    if args.smoke:
        plan.update(id=plan["id"] + "-smoke", ticks=900, seeds=[201], checkpointInterval=450,
                    candidateTrace={"from": 1, "to": 900})
    print(json.dumps(plan, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
