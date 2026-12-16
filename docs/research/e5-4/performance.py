"""Сводка этапов и контрольных сумм обычных запусков Runner."""
import hashlib
import json
from pathlib import Path


def digest(path):
    checksum = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            checksum.update(chunk)
    return checksum.hexdigest()


def read(path):
    return json.loads(path.read_text(encoding="utf-8"))


def summarize(root, name, runner, profile):
    folder = root / name
    status = read(folder / "run-progress.json")
    summary = read(folder / "summary.json")
    if status["status"] != "completed" or summary["status"] != "succeeded" or status["tick"] != 10000:
        raise ValueError(f"{name} — требуется завершённый прогон на 10 000 тиков")
    with (folder / "performance.jsonl").open(encoding="utf-8") as file:
        history = list(map(json.loads, file))
    # Первый отчёт на границе фазы включает предшествующую работу.
    edges = [history[0], *(next(x for x in history if x["phase"] == phase)
                            for phase in ("checkpointing", "exporting", "completed"))]
    cpu = [x["cpuSeconds"] for x in edges]
    cpu_stages = {k: round(b - a, 6) for k, a, b in zip(("simulation", "checkpoint", "export"), cpu, cpu[1:])}
    fields = ("configHash", "workerLimit", "simulationSeconds", "checkpointSeconds", "exportSeconds",
              "elapsedSeconds", "cpuSeconds", "ticksPerSecond", "peakWorkingSetBytes", "allocatedBytes",
              "checkpointBytes", "exportMilliseconds", "scale")
    stamps = {file.name: digest(file) for file in sorted(runner.glob("*.dll"))}
    return dict(name=name, profile=profile, profileSha=digest(root / (profile + ".json")),
                binaries=stamps, stateHash=summary["stateHash"], controllerStateHash=summary["controllerStateHash"],
                commandsJsonlSha=digest(folder / "commands.jsonl"), ledgerJsonlSha=digest(folder / "ledger.jsonl"),
                checkpointSha=digest(root / (name + ".save")), gzipSha=digest(folder / "decisions.jsonl.gz"),
                stageCpuSeconds=cpu_stages, beforeSavePeak=edges[1]["peakWorkingSetBytes"],
                beforeExportPeak=edges[2]["peakWorkingSetBytes"], decisions=read(folder / "decisions-storage.json"),
                recoveryBytes=(root / (name + ".save.economy-t10000.json")).stat().st_size,
                diagnosticsBytes=(folder / "economy-diagnostics.json").stat().st_size,
                exportBytes=sum(file.stat().st_size for file in folder.rglob("*") if file.is_file()),
                phasesMs={k: round(v["milliseconds"], 3) for k, v in status["phases"].items()},
                **{k: status[k] for k in fields})


def reexport(root, name):
    folder = root / name
    with (folder / "performance.jsonl").open(encoding="utf-8") as file:
        start = next(row for row in map(json.loads, file) if row["phase"] == "exporting")
    status = read(folder / "run-progress.json")
    if status["status"] != "completed" or status["startTick"] != 10000 or status["tick"] != 10000:
        raise ValueError(f"{name} — для экспорта загрузите готовую контрольную точку на t10000")
    return dict(name=name, stateHash=read(folder / "summary.json")["stateHash"],
                decisions=read(folder / "decisions-storage.json"), gzipSha=digest(folder / "decisions.jsonl.gz"),
                exportCpuSeconds=round(status["cpuSeconds"] - start["cpuSeconds"], 6),
                allocatedDuringExport=status["allocatedBytes"] - start["allocatedBytes"],
                peakWorkingSetBytes=status["peakWorkingSetBytes"], exportSeconds=status["exportSeconds"])


if __name__ == "__main__":
    import argparse
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("out", type=Path)
    parser.add_argument("old", type=Path)
    parser.add_argument("current", type=Path)
    parser.add_argument("--compat", type=Path, help="Сборка E5.4 до оптимизации экспорта")
    args = parser.parse_args()
    base = summarize(args.out, "base", args.old, "real-v1-1")
    compat = summarize(args.out, "compat", args.compat or args.current, "real-v1-1")
    industrial = summarize(args.out, "industrial", args.current, "real-v1-2")
    for field in ("configHash", "stateHash", "commandsJsonlSha", "ledgerJsonlSha", "controllerStateHash",
                  "checkpointSha", "gzipSha"):
        if base[field] != compat[field]:
            raise ValueError("Разные результаты 1.1 для поля " + field)
    before = reexport(args.out, "export-before")
    after = reexport(args.out, "export-after")
    for field in ("stateHash", "decisions", "gzipSha"):
        if before[field] != after[field] or before[field] != base[field]:
            raise ValueError("Разные результаты повторного экспорта для поля " + field)
    print(json.dumps(dict(runs=[base, compat, industrial], exports=[before, after]), indent=2))
