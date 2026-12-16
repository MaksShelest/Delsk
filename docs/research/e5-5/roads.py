"""Повторить карты E5.5 из неизменных снимков. python3 docs/research/e5-5/roads.py"""
from collections import deque
from hashlib import sha256
import json
from pathlib import Path

HERE = Path(__file__).resolve().parent
PROJECT = HERE.parents[2]
DESIGNS = PROJECT / "docs/vnext/maps"
SCENARIOS = PROJECT / "scenarios/vnext"


def neighbors(point):
    x, z = point
    return {(x + 1, z), (x - 1, z), (x, z + 1), (x, z - 1)}


def linked(network):
    start = min(network)
    visited = {start}
    pending = deque([start])
    while pending:
        for point in (neighbors(pending.popleft()) & network) - visited:
            pending.append(point)
            visited.add(point)
    return visited == network


def audit(design):
    network = set(map(tuple, design["initial_city_dirt_cells"]))
    main = set(map(tuple, design.get("main_road_cells", [])))
    squares, rings = [], []
    for x, z in sorted(network):
        if {(x+1, z), (x, z+1), (x+1, z+1)} <= network:
            squares.append((x, z))
        if {(x+i, z+j) for i in range(3) for j in range(3) if (i, j) != (1, 1)} <= network:
            rings.append((x, z))
    assert linked(network)
    if main:
        assert not squares and not rings and main < network and linked(main)
        assert sorted(len(neighbors(c) & main) for c in main) == [1, 1] + [2] * (len(main)-2)
        assert all(tuple(p["entry"]) in network for p in design["industrial_lots"])
    return dict(map=design["id"], width=design["width"], height=design["height"],
                paved=len(network), trunk=len(main), dirt=len(network-main),
                squares=len(squares), rings=len(rings),
                junctions=sum(len(neighbors(c) & network) >= 3 for c in network),
                ends=sum(len(neighbors(c) & network) == 1 for c in network))


def resolve(source, snapshot, name, title, trunk):
    design = json.loads((DESIGNS / (source + ".json")).read_text())
    before = audit(design)
    # Покрытие кладём только по осевым клеткам. Карманы для объезда остаются
    # в коридоре. Они проезжаемы и пригодны для работ, но не дают скорости.
    design.update(id=name, name=title, initial_city_dirt_cells=design["road_center_cells"],
                  main_road_cells=trunk, main_road_surface="OldRoad")
    if source == "long_tract_v2":
        design["passing_bays"] = "Unpaved shoulders along the inherited trunk and industrial streets"
    else:
        # Полоса для временного объезда в стороне от чужих участков, въездов и витрины.
        corridor = {tuple(c) for c in design["road_corridor_cells"]}
        corridor.update((x, 11) for x in range(23))
        design["road_corridor_cells"] = sorted(corridor, key=lambda p: (p[1], p[0]))
    after = audit(design)
    raw = json.dumps(design, ensure_ascii=False, separators=(",", ":")) + "\n"
    (DESIGNS / (name + ".json")).write_bytes(raw.encode())
    scenario = json.loads((SCENARIOS / (snapshot + ".json")).read_text())
    layout = scenario["layout"]
    scenario["id"] = layout["sourceId"] = name
    layout["sourceName"] = title
    layout["sourceSha256"] = sha256(raw.encode()).hexdigest()
    layout["passingBays"] = design["passing_bays"]
    layout["mainRoadSurface"] = design["main_road_surface"]
    for field in ("main_road_cells", "initial_city_dirt_cells", "road_corridor_cells"):
        head, *rest = field.split("_")
        layout[head + "".join(part.title() for part in rest)] = [dict(x=x, z=z) for x, z in design[field]]
    data = json.dumps(scenario, ensure_ascii=False, separators=(",", ":")) + "\n"
    (SCENARIOS / (name.replace("_", "-") + ".json")).write_bytes(data.encode())
    return before, after


if __name__ == "__main__":
    long_road = [[9, z] for z in range(12, 8, -1)] + [[x, 9] for x in range(10, 13)]
    long_road += [[12, z] for z in range(10, 14)] + [[x, 13] for x in range(13, 118)]
    rows = resolve("long_tract_v2", "long-tract-v2", "long_tract_v3", "Длинный тракт", long_road)
    rows += resolve("compact_valley_i6c8c", "compact-valley-i6c8c", "compact_valley_v2",
                    "Малая долина · Старая дорога", [[x, 12] for x in range(32)])
    print(json.dumps(rows, indent=2))
