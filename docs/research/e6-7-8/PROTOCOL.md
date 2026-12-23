# Воспроизведение E6.7.8

Команды выполняются из корня ветки research/e6-7-8-foundational-economy. Рассчитано в Linux на Python 3.12.14, NumPy 2.3.5, SciPy 1.17.0, SDK .NET 10.0.401. Запускать без оптимизации Python, чтобы не отключать проверки.

## Работа без игровых тиков

Лёгкий архив E678-research.zip содержит отчёты, инструменты, входы и минимальные зависимости от предыдущего исследования. Для ссылок на код Core и повторения движковых проверок нужен репозиторий. Для проверки готовых таблиц достаточно распаковать лёгкий архив и выполнить команды из его корня.

```bash
set -eu
export OPENBLAS_NUM_THREADS=1 PYTHONDONTWRITEBYTECODE=1
WORK=$(mktemp -d)
python3 -m venv "$WORK/venv"
. "$WORK/venv/bin/activate"
python3 -m pip install -r tools/E678/requirements.txt
python3 -m unittest discover -s tools/E678 -p 'test_*.py'
python3 tools/E678/run.py --check
```

Ожидаются 19 тестов и побайтное совпадение 42 файлов. Входы — [снимок 1.14](../../../tools/E678/inputs.json), [рецепты](../../../tools/E678/recipes114.csv), [ресурсы](../e6-7-7/data/resources.csv), [заявки](../e6-7-7/data/market.csv), измерения engine_*.csv и [параметры](../../../tools/E678/design.json). [Пересчёт](../../../tools/E678/run.py) без аргументов обновляет расчётные таблицы в data, не трогает движковые. Для собственного варианта создайте отдельный каталог. Пример изменяет только интервал сервиса в копии.

```bash
python3 - "$WORK/design.json" <<'PY'
import json,sys
from pathlib import Path
x=json.loads(Path('tools/E678/design.json').read_text())
x['service']['interval']=600
Path(sys.argv[1]).write_text(json.dumps(x,ensure_ascii=False,indent=2))
PY
python3 tools/E678/run.py --design "$WORK/design.json" --out "$WORK/case"
python3 tools/E678/run.py --design "$WORK/design.json" --out "$WORK/case" --check
```

Изменять численные параметры существующих рецептов, корзины, порта, ТО, износа и демографии. X, длина минуты и ставки зафиксированы. Структурные эксперименты, наборы населения, ролей и карт задаются в [trials](../../../tools/E678/trials.py), [alternatives](../../../tools/E678/alternatives.py), [expansion](../../../tools/E678/expansion.py), [frontier](../../../tools/E678/frontier.py). Новый тип товара потребует расширения схемы. Сравнения с A продолжают использовать зафиксированный контроль, тексты отчёта относятся к опубликованным параметрам. Для произвольной системы цен возможны несовместимый сценарий и остановка по проверке баланса.

## Аудит по первичным данным без симуляции

Отдельный E678-primary.zip содержит 200 исходных файлов и SHA256SUMS. В Git тяжёлые логи не включены. В папке репозитория укажите абсолютный путь к архиву и исполните блок. При наличии нового полного запуска используйте его OUT и пропустите распаковку. Проверяется последняя опубликованная конфигурация.

```bash
set -eu
OUT=$(mktemp -d)
unzip -q /workspace/E678-primary.zip -d "$OUT"
(cd "$OUT" && sha256sum --quiet -c SHA256SUMS)
```

```bash
export PYTHONPATH="$PWD/scripts" PYTHONDONTWRITEBYTECODE=1
mkdir -p "$OUT/control"
python3 - "$OUT" <<'PY'
from pathlib import Path
import sys
sys.path.insert(0,'tools/E678')
from catalog import extract
sys.path.insert(0,'tools/E677')
from audit import verify_d
out=Path(sys.argv[1])
verify_d(out/'series',out/'control')
extract(out,out/'control')
PY
cmp "$OUT/control/observed.json" docs/research/e6-7-7/data/observed.json
cmp "$OUT/control/inputs.json" tools/E678/inputs.json
cmp "$OUT/control/recipes114.csv" tools/E678/recipes114.csv
python3 tools/E678/verify_engine.py "$OUT" "$OUT/proof"
for file in "$OUT"/proof/*; do
  cmp "$file" "docs/research/e6-7-8/data/$(basename "$file")"
done
```

В архиве достаточно данных для отчёта и сверки событий, команд, состояния и проводок. Это не набор контрольных точек для продолжения игры. Для независимой пересборки двоичный хеш Runner может зависеть от сборки, путь к артефактам в cost.json относится к исходному запуску. Сверяйте профиль, входы, мир, команды, события, счета и поля отдельно. replay-B2 использует готовую ленту. Хеши контроллеров у City5 не подменяются хешем V9.

## Сборка и адресная регрессия в полном репозитории

```bash
set -eu
export DOTNET_PROCESSOR_COUNT=2 DELSK_WORKERS=2 PYTHONDONTWRITEBYTECODE=1
export PYTHONPATH="$PWD/scripts"
dotnet restore Delsk.sln --locked-mode --disable-parallel -m:1
dotnet build Delsk.sln -c Release --no-restore -m:1
dotnet restore tools/E677 --locked-mode --disable-parallel -m:1
dotnet build tools/E677 -c Release --no-restore -m:1
python3 scripts/extract_vnext_catalog.py --check
python3 scripts/extract_vnext_balance.py --check
python3 -m unittest discover -s tests/Checks
python3 -m unittest discover -s tests/Research.Lab
python3 - <<'PY'
from test_partitions import CITY, INDUSTRY, PRODUCTION_FLOW
from subprocess import run
extra=('CheckpointTests','EconomyCatalogTests','EconomyProfileTests','LabEconomyProfileTests',
       'MetricsColumnR1Tests','EntrepreneurTests','EconomicRecoveryTests','E61CheckpointTests')
classes=CITY+INDUSTRY+PRODUCTION_FLOW+tuple('Simulation.Tests.'+x for x in extra)
run(['dotnet','tests/Simulation.Tests/bin/Release/net10.0/Simulation.Tests.dll',
     *[arg for name in classes for arg in ('-class',name)]],check=True)
PY
```

Локально обе Release-сборки без ошибок и предупреждений, 228 адресных .NET без пропусков, 52 Checks, 240 Research.Lab, 19 тестов модели. Обе проверки источников выполнены. Итого 539. Полный состав CI, визуальные проверки и устройства этим числом не покрыты.

## Полная новая серия только в отдельном бюджете

**В этой итерации серия уже выполнена.** Повтор всех перечисленных ниже шагов заново израсходует 123 000 тиков. Для обычного пересчёта используйте первые два раздела. Скрипт использует прежние [matrix.py](../e6-7-6/tools/matrix.py) и [E677](../../../tools/E677/), создаёт данные в новом OUT, не меняет каталог экономик. При сбое перед продолжением проверить cost.json, лог, последний подтверждённый тик и смету. Не складывать разные попытки в один каталог.

```bash
set -eu
export DOTNET_PROCESSOR_COUNT=2 DELSK_WORKERS=2 PYTHONDONTWRITEBYTECODE=1
export PYTHONPATH="$PWD/scripts"
OUT=$(mktemp -d)
for step in A B profiles C E replay; do
  python3 tools/E678/engine.py "$OUT" "$step"
done
python3 tools/E678/verify_engine.py "$OUT" "$OUT/proof"
```

| Запись | Число | Длина | Сумма |
|---|---:|---:|---:|
| A, D 1.14 V9 | 5 | 6000 | 30 000 |
| B, City5 | 5 | 6000 | 30 000 |
| C, C V9 | 5 | 6000 | 30 000 |
| E*, E V9 | 5 | 6000 | 30 000 |
| B2 FAST | 1 | 1500 | 1500 |
| B2 SCIENTIFIC replay | 1 | 1500 | 1500 |
| **Итого** | **22** | **максимум 6000** | **123 000** |

В каждом основном ряду 42, 100, 101, 137, 211. Отказов движка, отброшенных пилотов и других игровых серий E6.7.8 нет. Проверка B2 дала идентичные мир, события и проводки. Повтор подтверждает одну траекторию. Ошибка первоначальной обработки эскроу возникла после завершения города и устранена повторным чтением его файлов. [Бюджет](data/budget.json) и [идентификаторы](data/engine_hashes.csv) включают контроль. Остаток до абсолютного лимита 27 000. Исследовательские прогнозы на 25 000 не запускают Core.
