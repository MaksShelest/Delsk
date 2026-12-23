"""Автономный пересчёт с сохранённым контрольным срезом движка."""

from argparse import ArgumentParser
from tempfile import TemporaryDirectory
from pathlib import Path
import chains, trials, mechanics, operations, policy, frontier, alternatives, report, expansion
from catalog import Model, DATA, HERE, read


def calculate(params, dest):
    if not __debug__:
        raise RuntimeError("Проверки нельзя отключать")
    dest.mkdir(parents=True, exist_ok=True)
    m = Model(params)
    m.emit(dest)
    for module in (chains, operations, mechanics, policy, trials, frontier, alternatives, report, expansion):
        module.run(m, dest)
    for name, count in {
        "chains114": 102,
        "chains115": 108,
        "entry": 108,
        "prices": 47,
        "recipes115": 108,
        "sources": 648,
        "experiments": 7,
        "frontier": 135,
        "portfolios": 216,
        "portfolios_holdout": 8,
        "investments": 3888,
        "search": 72,
        "validation": 36,
        "expansion": 144,
    }.items():
        assert len(read(dest / (name + ".csv"))) == count, name


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--design", type=Path, default=HERE / "design.json")
    parser.add_argument("--out", type=Path, default=DATA)
    parser.add_argument("--check", action="store_true")
    x = parser.parse_args()
    if x.design.resolve() != HERE / "design.json" and x.out.resolve() == DATA:
        parser.error("Для собственного проекта укажите отдельный --out")
    if not x.check:
        calculate(x.design, x.out)
        return
    with TemporaryDirectory() as td:
        tmp = Path(td)
        calculate(x.design, tmp)
        files = {f.name for f in tmp.iterdir()}
        expected = {
            f.name
            for f in x.out.iterdir()
            if f.is_file() and not f.name.startswith("engine_") and f.name != "budget.json"
        }
        mismatch = sorted(
            (expected ^ files)
            | {f for f in files & expected if (tmp / f).read_bytes() != (x.out / f).read_bytes()}
        )
        if mismatch:
            raise SystemExit("Отличия " + str(mismatch))
        print(len(files), "файлов совпали побайтно. Игровые тики не выполнялись.")


if __name__ == "__main__":
    main()
