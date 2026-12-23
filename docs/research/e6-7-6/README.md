# E6.7.6. Производство, местный рынок и V9

Основа 58092b222ee6f2c9755a1f197dc54bdd909630e3, объединение #165. Срез на 23 декабря 2026 года, Europe/Samara. Реализованы отдельный профиль 1.14 и поколение предпринимателей V9. Выбор лаборатории — FAST, 1.14 и V9. Профиль обычного визуального клиента остаётся 1.8. Явные планы и прежние режимы сохранены.

## Что показали короткие исследования

[Сравнение A–D](ECONOMY_RESULTS.md) выявило рост местных продаж жителям в 8,47 раза при снижении оборота между предпринимателями на 48,60%. В D на молоко пришлось 1 654 из 1 661 местной единицы. Выросла расчётная отдача переработки, но наибольшая получена в B с V8. Остаются проблемы ассортимента, кооперации и загрузки. [Планы владельца](OWNER.md) позволяют проверить позднюю динамику.

* [Контроль](BASELINE.md), [условия 1.14](ECONOMY_1_14.md), [методика](PROFITABILITY.md) и [результаты по цепочкам](PRODUCTION_CHAINS.md).
* [Жизненный цикл заявок](CONSUMER_ORDERS.md), [ставки B2B](B2B_TAX.md), [решения V9](V9_ARCHITECTURE.md), [аудит V8 и V9](DECISION_AUDIT.md), [причины простоев](LOGISTICS.md).
* [Производительность и доказательства](PERFORMANCE.md), [восстановление работы](PROGRESS.md), [исходные таблицы](data/), [планы A–F](plans/) и [команды анализа](tools/).

## Порядок испытаний

В каждом основном варианте одинаковы long_tract_v3, seed 42, 100, 101, десять Medium с алгоритмическим №1, резерв 60, интервал 5, Normal, срез 30, контрольные точки через 1000, ×1,00 и FAST. Проверяем фактически применённые параметры и открытие всех десяти участников. Сопоставление A с E6.7.5 по хешам мира и памяти прошло на всех трёх seed. Данные не объединяются с предыдущей итерацией.

| Набор | Объём в тиках |
|---|---:|
| A, B, C, D × 3 × 6000 | 72 000 |
| Пилоты C и D на seed 42, исключены из средних | 12 000 |
| Ставки 0 и 5%, сроки ноль и короткие, ценовой потолок, ×1,10 и SCIENTIFIC | 42 000 |
| Продолжение из тика 5000 | 1 000 |
| Всего по журналам Runner | 127 000 |
| Chromium, четыре мира по 240, первая попытка 120, повтор 120 и 600 | 1 800 |
| Всего за итерацию | **128 800** |

Остановили очередь пилота перед созданием следующего мира, когда потребовалась переработка оценки. Затем повторили C и D на новой сборке. Все начатые миры включены в бюджет. Максимум 6000. Длинные серии оставлены владельцу. Тестовые фикстуры, загрузка формы и пересчёт архивов не входят в тики исследования. При восстановлении не перезапускали матрицу.

## Воспроизведение

Из корня репозитория в Linux. Запускайте в чистом каталоге результатов вне Git. Файлы в data пересчитываются на месте. Для точного воспроизведения важны разные стадии разработки. Соберите Research.Runner в Release на ревизиях d91442de для first, 41d74fad для proto и 93804f06 для run. При сборке в другом каталоге могут меняться метаданные DLL. Поле commit у исходных манифестов пустое. [Отпечатки измеренных сборок](data/evidence.json) сохранены раздельно и сверены с фактическими DLL. Для нового сравнения на единой итоговой сборке можно использовать её копии для first и run. Для воспроизведения старого пилота используйте исходную ревизию.

```bash
export DOTNET_PROCESSOR_COUNT=2
D=docs/research/e6-7-6
OUT=$(mktemp -d)
for pair in first:d91442de proto:41d74fad run:93804f06
do
  tag=${pair%:*}
  rev=${pair#*:}
  git worktree add --detach "$OUT/src-$tag" "$rev"
  dotnet build "$OUT/src-$tag/src/Research.Runner" -c Release
  cp -r "$OUT/src-$tag/src/Research.Runner/bin/Release/net10.0" "$OUT/$tag"
done
python3 "$D/tools/baseline.py"
python3 "$D/tools/matrix.py" "$OUT/series" first-B-42 first-A-42 first-A-100 first-B-100 first-A-101 first-B-101
python3 "$D/tools/matrix.py" "$OUT/series" proto-D-42 proto-C-42
python3 "$D/tools/matrix.py" "$OUT/series" run-D-42 run-C-42 run-D-100 run-C-100 run-D-101 run-C-101 run-D-42-resume run-D-42-tax0 run-D-42-tax5 run-D-42-now run-D-42-short run-D-42-cap run-D-42-110 run-D-42-science
for v in 13 14
do
  python3 scripts/research_chains.py "$OUT/series/profiles/real-v1-$v.json" docs/research/e6-7-5/data/sales.csv "$D/data/$v"
done
python3 "$D/tools/results.py" "$OUT/series"
python3 "$D/tools/rollup.py"
python3 "$D/tools/check_modes.py" "$OUT/series"
python3 "$D/tools/check_export.py" "$OUT/series/run-D-42/run" "$D/plans/D.json"
```

[Матрица](data/matrix.csv) хранит измерения каждого seed и применённые параметры. [Сводка](data/means.csv) и [разности](data/effects.csv) воспроизводятся одним rollup.py из сохранённых CSV. У денежных колонок исходных таблиц масштаб 100. Процентные показатели вычисляются из сумм, нулевой знаменатель оставляет пустое значение. Платежи, исполненные договоры, проданные единицы и расчётные альтернативы разделены. Для вариантов ставки, сроков и ограничения цены использован только seed 42. Проверка гипотез на нём не даёт статистической гарантии.

## Регрессия

```bash
dotnet build Delsk.sln -c Release
export PYTHONPATH="$PWD/scripts"
python3 -m unittest discover -s tests/Checks
python3 -m unittest discover -s tests/Research.Lab
python3 scripts/extract_vnext_catalog.py --check
python3 scripts/extract_vnext_balance.py --check
python3 scripts/check_research_city_ui.py
python3 scripts/check_research_675.py --live
python3 scripts/check_research_674.py --live --output "$OUT/browser-674"
```

Выбранные классы .NET для этого среза запускаются после сборки отдельной командой.

```bash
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

Выполнены Release без предупреждений, 228 адресных тестов .NET, 240 тестов лаборатории, 52 проверки инструментов, обе сверки источников каталога, Chromium 154 и импорт новых и старых планов. Штатные пороги и состав GitHub Actions сохранены.
