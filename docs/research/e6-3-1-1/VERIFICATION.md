# Проверка и воспроизведение

## Исходники и цена опытов

21 декабря 2026 года, Europe/Samara. В master `92ecc68d` нет E6.3.1. Рабочая ветка `feature/e6-3-1-1-economic-recovery` основана на `feature/e6-3-1-economic-planning`, `52f886e99dbb301a6a210056840d15d6205d14a0`. [План](data/design.json) и [изоляция](tools/isolate.py) вошли в `678be25f`, [наблюдения](data/factors.json) в `c4c21a53` до изменения поведения. Поведение финальной серии — `62f19348816172710de937e145b2046b099e9eb3`. Ниже указаны и промежуточные версии. После заморозки менялись проверки, анализ и документы.

| Работа | Стоимость, тики |
|---|---:|
| T1–T5, изолированная сборка базы | 30000 |
| TE на 1de8cc7f, TR и TX на b990ccc8 | 18000 |
| TQ, UX, HX, NX, включая повтор T после уточнения ключа | 24000 |
| Семь префиксов, повторы границы и 14 продолжений | 10213 |
| XB, XF, XX, YB, YF, YX | 36000 |
| M1, смешанный мир только для проверки версий и ZIP | 1500 |
| **Фактически** | **119713 из 120000** |

В проспективных парах оплачены t+1 шагов поиска, t mod 100 повторов до контрольной границы и два продолжения по 500. Расходы 1479, 1447, 1489, 1467, 1457, 1467, 1407. Осталось 287. Не запускались дополнительные длинные миры. Пропущенных или аварийных исследовательских запусков нет. Сборка, чтение истории, тесты, платформенные пробы и проверка формы отделены от исследовательских тиков.

У [манифеста](data/manifest.json) 38 миров Normal. В том числе 20 архивных A/B/C/F/P по T U H N. [Исходный манифест](../e6-3-1/data/manifest.json) задаёт соответствие каталогам E6.A2 и E6.3.1. Сверены входы, карта, настройки за исключением меняемой политики, роли, первое состояние, runtime, сборки и фактические kind. Для повторно используемых миров совпали хеши команд, событий, состояния контроллеров, мира и диагностики. Вариант F отмечен `ea64b3d4…+F` и использует ровно те пять DLL, что и TF. У него тот же kind, что у B, поэтому проверяется и сборка. Контроль TB в E6.3.1 повторил исторический B. В новой работе дополнительно совпали мир, диагностика, команды и события у TB/T1, T3/T5 и TX/TQ. Память разных политик не обязана совпадать. У TX/TQ меняется ключ трёх записей CollectPaid.

## Пересчитать опубликованное без симуляции

Из корня репозитория с Python 3 и Git. Анализ использует только файлы в Git. Проверяются суммирование по предпринимателям, отраслям, товарам, интервалы, исключение лидеров, хеши повторов и архивов, версия финальной сборки, бюджет и обе ветви каждой пары. [Скрипт](tools/verify.py) без аргументов ничего не записывает.

```sh
python3 docs/research/e6-3-1-1/tools/verify.py
git diff --exit-code 62f19348 HEAD -- src config scenarios tools/E631Study
git diff --check 52f886e9 HEAD
```

## Повтор с исходными журналами

Ниже приведён отдельный протокол повторения с новым бюджетом. Не добавляйте его к уже выполненной серии. Нужны Linux, полная история ветки, SDK из global.json и Python с tarfile.data_filter. OLD и ANCIENT обозначают архивы Normal. В выполненной серии это `/workspace/E631/artifacts/e631` и `/workspace/E6A2/artifacts/e6a2`. Исходные данные этой итерации находятся в `/workspace/E6311/artifacts/e6311`. Сырые журналы, checkpoint и бинарные файлы в Git не входят.

Для восстановления архивов отдельно приведены [команды E6.A2](../e6-a2/EXPERIMENTS.md) и [E6.3.1](../e6-3-1/VERIFICATION.md). Строгая сверка старых хешей требует оригиналов архивов и сборки F. Если абсолютные пути, компилятор или бинарные файлы изменились, зафиксируйте отдельный манифест репликации, сравните команды и состояния с контрольными значениями. Новая сборка F требует повторного контроля. Тайминги, пути сборки и объёмы аллокаций не являются детерминированными результатами.

```sh
ROOT="$PWD"
D="$ROOT/docs/research/e6-3-1-1"
DATA="$ROOT/artifacts/e6311-repeat"
OLD=/workspace/E631/artifacts/e631
ANCIENT=/workspace/E6A2/artifacts/e6a2
mkdir -p "$DATA/tables"
cp "$D/data/design.json" "$DATA/tables/"
cp -a "$OLD/copy" "$DATA/copy"
python3 "$D/tools/isolate.py" "$DATA"
python3 "$D/tools/series.py" "$DATA" T1 T2 T3 T4 T5
python3 "$D/tools/factors.py" "$DATA" "$OLD" "$DATA/tables"
git worktree add --detach "$DATA/economics" 1de8cc7f
git worktree add --detach "$DATA/order" b990ccc8
git worktree add --detach "$DATA/final" 62f19348
cd "$DATA/economics"
dotnet build src/Research.Runner -c Release -m:1 -p:RestoreLockedMode=true
python3 "$D/tools/series.py" "$DATA" TE
cd "$DATA/order"
dotnet build src/Research.Runner -c Release -m:1 -p:RestoreLockedMode=true
python3 "$D/tools/series.py" "$DATA" TR TX
cd "$DATA/final"
dotnet build src/Research.Runner -c Release -m:1 -p:RestoreLockedMode=true
dotnet build tools/E631Study -c Release -m:1 -p:RestoreLockedMode=true
python3 "$D/tools/lines.py" "$DATA" "$DATA/tables" T1 T4 TE TR TX
python3 "$D/tools/series.py" "$DATA" TQ UX HX NX
python3 "$D/tools/forks.py" "$DATA" run 36000
python3 "$D/tools/forks.py" "$DATA" "$DATA/tables"
python3 "$D/tools/series.py" "$DATA" XB XF XX YB YF YX
python3 "$D/tools/mixed.py" "$DATA" run
python3 "$D/tools/mixed.py" "$DATA" "$DATA/tables"
cd "$ROOT"
python3 "$D/tools/measure.py" "$DATA" "$OLD" "$ANCIENT" "$DATA/tables"
```

[series.py](tools/series.py) использует параметры [run.py](../e6-3-1/tools/run.py). У всех новых сравнений по 6000 тиков с условиями из [плана](data/design.json). [measure.py](tools/measure.py) можно отдельно запускать на готовых каталогах. Выход направляйте в отдельную папку. Первое чтение архива ошибочно включило V1 в список контроллеров памяти V2. Признак исправлен, отчёт полностью пересчитан без повторных шагов. В [mixed.json](data/mixed.json) отдельно зафиксирован запуск `17921/6`. Проверены все шесть видов по местам, версии, названия в report.md и целостность ZIP. Протокол загрузки и replay проверен независимо тестами.

## Проверки кода

| Проверка | Выполнено |
|---|---|
| Delsk.sln Release и E631Study Release | Успешно, без ошибок и предупреждений |
| Целевые .NET | 141 из 141, 0 пропусков. Повтор после расширения теста рейсов также успешен |
| Python Research.Lab | 207 из 207 |
| Форма города | Chromium 154, три успешные проверки конфигурации, четыре версии по местам и восстановление пары |
| Godot 4.7.2 Mono Linux | Debug и ExportRelease. По 5 сборок в каждом аудите, обычный клиент без Developer, в ExportRelease отсутствует Debug UI |
| Импорт и headless smoke | 99 из 99 ресурсов. Базовые 62 точки, выборы 40, поддержка 120, остановка голосования, физика 81, торговля 220, пищевая цепочка 609. Проверены хеши и загрузки |

```sh
dotnet build Delsk.sln -c Release -m:1 -p:RestoreLockedMode=true
dotnet tests/Simulation.Tests/bin/Release/net10.0/Simulation.Tests.dll -noColor -noLogo -parallelMode none \
  -class Simulation.Tests.EconomicRecoveryTests -class Simulation.Tests.EconomicPlanningTests \
  -class Simulation.Tests.EntrepreneurTests -class Simulation.Tests.EnterpriseFlowTests \
  -class Simulation.Tests.EnterpriseReviewTests -class Simulation.Tests.HybridControllerTests \
  -class Simulation.Tests.IndustrialLaborTests -class Simulation.Tests.FreeTradeTests
python3 -m unittest discover -s tests/Research.Lab
python3 scripts/check_research_city_ui.py --chromium /usr/bin/chromium --output artifacts/e6311/ui
```

Для повторения проверки клиента из корня задайте путь к исполняемому Godot 4.7.2 Mono в переменной GODOT. Использованы шаги [штатной проверки](../../../.github/workflows/platform.yml).

```sh
g=src/Client.Godot
b=artifacts/e6311-client
mkdir -p "$b/checks"
dotnet build $g/Delsk.Client.csproj -c Debug -m:1 -p:RestoreLockedMode=true
dotnet run --project tools/AssemblyAudit -c Release -- $g/.godot/mono/temp/bin/Debug
python3 scripts/prepare_godot_asset_import.py --source $g --output $b/asset-import/source --report $b/asset-import/staged.json
python3 scripts/run_check.py --log-directory $b/checks --name godot-import --timeout 120 -- "$GODOT" --headless --path $b/asset-import/source --editor --import
python3 scripts/reuse_godot_imports.py --source $b/asset-import/source --target $g --report $b/asset-import/reused.json
python3 scripts/reuse_godot_imports.py --source $g --verify-only --report $b/import-completeness.json
python3 scripts/run_check.py --log-directory $b/checks --name godot-smoke --timeout 30 -- "$GODOT" --headless --path $g -- --smoke --report "$PWD/$b/platform-probe.json"
python3 scripts/verify_platform_probe.py --report $b/platform-probe.json --log-prefix $b/checks/godot-import --log-prefix $b/checks/godot-smoke
dotnet build $g/Delsk.Client.csproj -c ExportRelease -m:1 -p:RestoreLockedMode=true
dotnet run --project tools/AssemblyAudit -c Release -- $g/.godot/mono/temp/bin/ExportRelease --no-debug-ui
```

## Покрытие рисков

1. **Пункты 1–9.** [EconomicRecoveryTests](../../../tests/Simulation.Tests/EconomicRecoveryTests.cs) сравнивает покупку при периодах зарплаты 30, 60 и 120, ближайшую альтернативу, обязательство, край отсрочки, отказ без выгоды, недостаток оборотных денег. В подготовленной фикстуре после выбора модели проходят покупка конкретного экземпляра, поездка, установка, автоматическая добыча, назначение имеющейся машины и доставка через Core. Часть команд задаёт сам тест. Естественное исполнение всех стадий проверено отдельно в Normal.
2. **10–15.** Два источника и смена доступности, собственный полуфабрикат, дорогой и выгодный импорт, частичный спрос, истечение, остаток, реальная смена рецепта, выпуск и оплата. Исходное предположение теста о выгоде переработки при цене 1,00 оказалось неверным из-за времени операций. Сохранены этот случай и отдельный выгодный при 1,50. Правила игры не менялись.
3. **16–20.** [EconomicPlanningTests](../../../tests/Simulation.Tests/EconomicPlanningTests.cs) и парные наблюдения проверяют два порядка, альтернативу F, запрет необоснованной смены, дедлайн, остатки, поступления, оплату магазина, равные периоды и общий чек. В новом тесте для F сначала получена равная занятость, затем превышение горизонта при слишком далёком источнике. Для положительного случая взят соседний доступный склад. Случай равной занятости оставлен как отрицательный. Длинные перевозки через предел отсеиваются календарём.
4. **21–30.** Индивидуальные политики, сохранённый план лаборатории, активная покупка и намерение, проверка kind, смена продукта, ограниченность памяти, отсутствие чужого склада, мира и seed в наблюдении. Смешанная сессия сохраняется на t380, продолжена до t710. Совпали лента команд, хеши контроллеров и мира. Отдельно воспроизведены команды replay. V1, V2, V2P631, Hybrid V1 покрыты целевыми тестами, исторические A/B/C/P/F дополнительно проверены по материалам запусков.

Полная матрица CI, физические устройства Windows и Android, длительный горизонт возврата и качество графики этим набором не проверены.
