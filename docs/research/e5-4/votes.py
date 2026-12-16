"""Проверка итогов голосования и экспорт фактических весов из observations.jsonl.gz."""
import argparse
import base64
import csv
import gzip
import json
import sys
from collections import Counter
from pathlib import Path


def ballots(world):
    roster = {p["actorId"]: p["industryId"] for p in world["startingSpecializationRoster"] or []}
    for vote in world["electionResults"]:
        groups = vote["employment"]
        weights = vote["ballots"]
        assert len({g["group"]["value"] for g in groups}) == len(groups)
        assert len({b["voter"]["value"] for b in weights}) == len(weights) == world["count"] + 1
        employed, received = Counter(), Counter()
        for g in groups:
            employed[g["owner"]["value"]] += g["headcount"]
        assert sum(employed.values()) + vote["unemployed"] == vote["population"]
        for b in weights:
            assert employed[b["voter"]["value"]] == b["workerWeight"]
            received[b["candidate"]["value"]] += b["baseWeight"] + b["workerWeight"]
        assert dict(received) == {t["candidate"]["value"]: t["weight"] for t in vote["tally"]}
        assert sum(received.values()) == vote["totalWeight"]
        winner = next((p for p, n in received.items() if n * 2 > vote["totalWeight"]), None)
        assert winner == (vote.get("winner") or {}).get("value")
        for b in weights:
            actor = b["voter"]["value"]
            yield dict(run=world["run"], tick=vote["votingTick"], population=vote["population"],
                       unemployed=vote["unemployed"], total=vote["totalWeight"], voter=actor,
                       startingIndustry=roster.get(actor, ""), workers=employed[actor],
                       block=b["baseWeight"] + b["workerWeight"], candidate=b["candidate"]["value"],
                       received=received[actor], winner=winner)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--save", type=Path, help="Сохранение перед сравнением инвестиций")
    args = parser.parse_args()
    if args.save:
        data = gzip.decompress(base64.b64decode(json.loads(args.save.read_text())["payloadJson"]))
        d = json.loads(json.loads(data)["worldJson"])
        rows = list(ballots(dict(run="investment", count=len(d["actors"]) - 1,
                                 startingSpecializationRoster=d["config"]["startingSpecializationRoster"],
                                 electionResults=d["elections"]["results"])))
    else:
        with gzip.open(Path(__file__).with_name("observations.jsonl.gz"), "rt", encoding="utf-8") as source:
            rows = [r for line in source if (w := json.loads(line)).get("electionResults") for r in ballots(w)]
    if not rows:
        raise SystemExit("В этом наборе результатов нет бюллетеней")
    writer = csv.DictWriter(sys.stdout, fieldnames=rows[0].keys(), lineterminator="\n")
    writer.writeheader()
    writer.writerows(rows)


if __name__ == "__main__":
    main()
