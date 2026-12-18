# Протокол E6.A

18 декабря 2026 года, Europe/Samara. Источник — [master после PR 149](https://github.com/MaksShelest/Delsk/commit/071953af76c1c8d540c96cfa1a0f0615818d1134), полный SHA `071953af76c1c8d540c96cfa1a0f0615818d1134`. Исходная локальная ветка work была чистой, но отставала. После получения удалённых ссылок проверена вершина master и от неё создана `audit/e6a-comprehensive-system-audit`. Перед публикацией master проверен повторно. Набор инструментов зафиксирован в `534a66a267c757cbe76de5a238a6879e1e169122`, измерительные тесты и RouteProbe в `3adee26de69756788f1aca5ebd9fb4c309ea82cc`. Номера указывают на опубликованные исходники. Миры запускались по мере добавления изолированных диагностик, без изменений производственного кода, исходных настроек и игровых сценариев. В исходных manifest Runner поле commit пусто. Сведения о базе получены из Git.

[Манифест](manifest.json) содержит общие настройки, команды, SHA-256 исходников и компактных результатов. [Миры](worlds.json) хранят конфигурации, хеши карт, профилей, мира, контроллеров, записей и выбранных первичных файлов. Имена в rawFiles даны относительно каталога run соответствующей серии. `decisionsHash` взят из decisions-storage.json. Показания часов, исходные имена путей, локальные журналы и точные байты двоичного файла Runner не обязаны совпасть при новой сборке. Сравнивать следует входы, хеши симуляции, результаты и команды. В репозитории нет исходных многогигабайтных журналов. Для их восстановления нужен новый запуск.

## Бюджет

| Опыт | Конфигурация и цель | Фактически выполнено |
|---|---|---:|
| M1, M2 | Тракт v3, seed 42, 1.7 против 1.8, шесть владельцев | 2 × 7 000 |
| M3, M4 | compact_valley_i6c8c, seed 42, 1.7 против 1.8, шесть владельцев | 2 × 6 500 |
| M5 | Тракт v3, 1.8, заранее заданный seed 314159, шесть владельцев | 6 000 |
| M6 | Тракт v3, 1.8, seed 42, десять владельцев | 6 000 |
| F | Полный повтор M2 с другим наблюдателем | 7 000 |
| K | Префикс M2, одиночный процесс, два параллельных, запись в t400, продолжение, повтор команд | 5 × 800 + 400 |
| D0 | Префикс M2 с Hybrid у первого, четыре варианта с t1440 по t2200 | 1 440 + 4 × 760 |
| R и N | 15 опытов эталона и естественного старта, повтор R8a, ранняя остановка | 13 093 + 900 + 268 |
| **Итого** | **Новые исследовательские тики, включая повторы и остановку** | **69 141** |

Длиннейший мир 7 000 тиков. Восстановление K начинается с t400, конечная отметка 800. Общие префиксы учитываются по фактически исполненным шагам. Остановка R после 268 шагов связана с границей наблюдения заработной платы, исправлен только внешний измеритель. Для R опубликован [собственный манифест](reference-manifest.json) с конфигурацией каждого входа, версиями и ограничениями. Повтор D0 описан в [A10](LLM_ARCHITECTURE.md), включая уменьшенную задержку адаптера. Обычные тесты, проверки прогнозов при t0, пассивная обработка, исторические E6.0 в бюджет не входят. Отдельно у малых технических проб AR-01 было 76 + 77 + 77 шагов и ещё 76 шагов независимого воспроизведения в памяти. В шести новых тестах измерений 199 шагов на малых фикстурах. Даже с однократным добавлением этих 505 шагов получается 69 646. Повтор штатных тестов в эту оценку не входит.

## Повтор без новых тиков

Из корня репозитория в Bash, Python 3.12 без `-O`. Команда проверяет файлы манифеста, наличие целей ссылок, структуру карточек, фактические связи таблиц и контрольные суммы. Вторая команда заново проверяет данные эталонов. Для проверки исходной попытки есть `--source "$root"`, включая сырые хеши и посрочное сравнение с K. При новом запуске сырые тайминги изменятся. Ключ `--index` предназначен для пересборки манифеста авторами при обновлении публикации, запускать его для проверки опубликованной версии не нужно.

```bash
python3 scripts/e6a/check.py
sha256sum -c docs/research/e6-a/decision-sha256.txt
python3 tools/E6Reference/check.py docs/research/e6-a/reference.jsonl | cmp - docs/research/e6-a/reference.csv
```

## Полное воспроизведение

Linux x64, Bash, Git 2.52, .NET SDK 10.0.401, runtime 10.0.12, Python 3.12.14. Квота 4 CPU и 16 ГиБ. Runner собран в Release, schemaVersion 32, rulesVersion production-recipes-1. Для исходного набора использовано `DOTNET_PROCESSOR_COUNT=2`. Указать новый каталог, оставить место для журналов и промежуточного экспорта. Команды не делают checkout и не очищают данные. Экономики экспортируются из одного базового входа. Игровая цена, PRNG и права в выполняемых мирах не подменялись.

```bash
set -euo pipefail
export DOTNET_PROCESSOR_COUNT=2
root=artifacts/e6-a
out="$root/tables"
mkdir -p "$out"
dotnet restore Delsk.sln --locked-mode --disable-parallel -m:1
dotnet build Delsk.sln -c Release --no-restore --disable-build-servers -m:1
for tool in tools/E6Flow tools/E6Decisions tools/E6Reference tools/E6Architecture tools/E6Architecture/RouteProbe
do
  dotnet restore "$tool" --locked-mode --disable-parallel -m:1
  dotnet build "$tool" -c Release --no-restore -m:1
done
runner=src/Research.Runner/bin/Release/net10.0/Research.Runner.dll
dotnet "$runner" --export-i6c8-profiles config/vnext/economy.i4-mobile-equipment.json "$root/profiles"
cp config/vnext/balance.b1.json "$root/profiles/"
python3 scripts/e6a/worlds.py "$root" M2 M1 M4 M3 M5 M6
python3 scripts/e6a/analyze.py "$root" "$out"
python3 scripts/e6a/metrics.py "$out" --root "$root" --worlds M1 M2 M3 M4 M5 M6
python3 scripts/e6a/market.py "$root" --out "$out"
python3 scripts/e6a/math_audit.py "$root/profiles/real-v1-8.json" "$out" --series "$root"
dotnet run --file scripts/e6a/math_access.cs -c Release -- "$root/profiles/real-v1-8.json" > "$out/math-access.csv"
```

[worlds.py](../../../scripts/e6a/worlds.py) запускает по два независимых процесса, `--jobs 1` оставляет один. Использованы baseline, обычная новая партия, алгоритмический игрок №1 и остальные Medium, self, продолжение после победы, интервал решения 5, резерв 6 000 minor. Флаги подробной диагностики, прогресса, профиля хоста и сжатия перечислены в коде. Разрешение продолжать не означает, что наступила победа. Число участников, профиль, статус, средства и итоговые горизонты проверяет [анализатор](../../../scripts/e6a/analyze.py). `cleanComparisonEligible` истинно, `researchModified` ложно у всех шести M. Дополнительные контрольные серии не включаются в городскую пару.

```bash
dotnet tools/E6Flow/bin/Release/net10.0/E6Flow.dll "$root"
python3 scripts/e6a/flow.py "$root" "$out"
python3 scripts/e6a/continuity.py "$root"
dotnet tools/E6Decisions/bin/Release/net10.0/E6Decisions.dll "$root/profiles/real-v1-8.json" "$root/D0"
python3 tools/E6Decisions/check.py "$root/M2/run" "$root/D0"
ref=tools/E6Reference/bin/Release/net10.0/E6Reference.dll
dotnet "$ref" > "$out/reference.jsonl"
python3 tools/E6Reference/check.py "$out/reference.jsonl" > "$out/reference.csv"
dotnet "$ref" R8a > "$out/repeat-R8a.jsonl"
dotnet run -c Release --project tools/E6Architecture/RouteProbe -- "$root/AR"
dotnet run -c Release --project tools/E6Architecture -- "$root/AR/size.json"
cmp "$root/AR/probe.json" docs/research/e6-a/architecture-route.json
cmp "$root/AR/size.json" docs/research/e6-a/architecture-size.json
```

Повтор F специально привязан к M2 без достигнутой победы. При иной версии сценария он остановится на расхождении. Код не обращается к чужим запасам из контроллера. Дополнительные сведения мира получает отдельный наблюдатель уже после шага. AR читает архив базового коммита, для него нужен доступный объект Git. Поле `failure=true` означает воспроизведение дефекта, опция `--assert-fixed` для проверки будущего исправления сейчас должна завершаться отказом. Неверный ранний опыт R заново создавать не требуется. В D0 использован тестовый адаптер без запросов к живым моделям и внешним сервисам.

## Сверки и отказы

| Проверка | Итог на момент подготовки |
|---|---|
| Удалённая база | На push `071953a` успешно прошли [Core and research slice](https://github.com/MaksShelest/Delsk/actions/runs/50348949885) и [H2 retained late worlds](https://github.com/MaksShelest/Delsk/actions/runs/50348949775). Это отдельный статус от CI ветки. |
| Restore и сборка | Основное решение и пять изолированных проектов в Release, locked restore, финальная сборка прошла. В полном решении 0 ошибок и предупреждений. Добавленные утилиты отдельно от решения и обычного клиента. |
| C# | 160 + 20 + 35 + 18 = **233** целевых теста, 0 ошибок, отказов, пропусков. Шесть новых тестов входят в первые 160. Два фильтра второго запуска не выбрали классы, в последнем переданы их точные имена. |
| Python | Checks 52, Research.Lab 192, все прошли. Первый запуск Lab занял 84,028 с параллельно с исследованиями, без лимита. Проверка штатной обёрткой с порогом 60 с при меньшей нагрузке заняла 38,601 с по unittest, код 0. Сообщение xdg-open в первом наборе не было проверкой оконного клиента. |
| Каталог и баланс | `python3 scripts/extract_vnext_catalog.py --check` и `python3 scripts/extract_vnext_balance.py --check` прошли. |
| Малая проба и анализаторы | Устойчивый InvalidRoute в AR-01. Повторы AR, R8a, математики и хешей F/K, сверка всех шести ZIP, денег, выпуска, профилей и хешей, парное решение D0, контроль вторичного расчёта. |
| Общий xUnit до добавления тестов | Ошибочный `--noColor` отклонён. Исправленная команда `timeout 780 dotnet tests/Simulation.Tests/bin/Release/net10.0/Simulation.Tests.dll -noColor -noLogo -maxThreads 1` завершилась по таймауту 124 при других нагрузках, без итоговой сводки. Это все группы в одном процессе. В CI разные наборы запускаются отдельно. Общая локальная регрессия не подтверждена. |
| Штатная сверка M1 | `python3 scripts/verify_results.py "$root/M1/run"` прерывается в `fleet_audit.py:121`. Частная занятость 35 плюс 1 свободный не покрывают население 48. Ещё 12 заняты в публичном секторе. [MET-02 и MET-04](METRICS_AUDIT.md). Последующие стадии данной команды не пройдены. |
| Первичные технические ограничения | В незавершённых выгрузках ещё не было economy-diagnostics.json. Обработка повторена на завершённых файлах. Ошибки компиляции диагностик F и D0 устранены до исполнения. Для файлового C# анализа A2 снята ненужная сборка AOT после NU1903 для ILCompiler. Политики NuGet основного проекта не менялись. |
| Вне проверки | Полное покрытие всех платформ и старых версий, нативные устройства, визуальное качество, живая Ollama, длинные экономические горизонты, точная окупаемость, статистическая репликация по многим seed и доказательство оптимума. |

Целевые фильтры xUnit приведены по фактически запущенным классам. Пример повторения на собранном решении.

```bash
suite=tests/Simulation.Tests/bin/Release/net10.0/Simulation.Tests.dll
run_e6a_classes() {
  local filters=() name
  for name in "$@"
  do
    filters+=(-class "Simulation.Tests.$name")
  done
  dotnet "$suite" -noLogo -noColor -maxThreads 1 "${filters[@]}"
}
run_e6a_classes E6aMeasurementTests FreeTradeTests ProductionFlowTests Industry17Tests HybridControllerTests CheckpointTests CommandsAndEconomyTests LogisticsQueueTests TimingAndMarketTests
run_e6a_classes ProjectionHashR2Tests NpcRouteCacheTests H2FreightMovementTests IndustrialMeasurementsTests H2RoadStagesTests NpcCheckpointG1Tests NpcRecoveryG1Tests
run_e6a_classes CapitalDemandTests
dotnet "$suite" -noLogo -noColor -maxThreads 1 -class ActiveClockTests -class Simulation.Tests.I2SteeringTests -class Simulation.Tests.I2SafetyTests -class Simulation.Tests.I2LegacyControlTests
python3 scripts/run_check.py --name ci-tools-unit --timeout 30 --log-directory "$root/checks" -- python3 -m unittest discover -s tests/Checks -v
python3 scripts/run_check.py --name research-lab-unit --timeout 60 --log-directory "$root/checks" -- python3 -m unittest discover -s tests/Research.Lab -v
```
