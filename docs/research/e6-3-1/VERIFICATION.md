# Проверка и воспроизведение

## Исходники и цена серии

| Назначение | Ревизия или источник |
|---|---|
| master после принятия #155 | `92ecc68d60035e4bcce590fdf3dea55e514c0eca`, [снимок контрольной Release](data/control.sha256) |
| Исходники архивов A/B и проба F | `ea64b3d4f90f5dac90a19c6a50a03c1d16bcf0b6`, [построитель F](../e6-a2/tools/probe.py) |
| Предварительный протокол, прогнозы до исходов, обе ветви | `03dc13b63b466dfbfb66291537c76ce11ce8d683` |
| Повторная оценка и все новые миры кроме NF | `f7ce1febf00c6813d288a49346e4286a9e2c49f7` |
| Контроль H04 на фиксированном снимке, постобработка | `39fdc6c513f03142886a54abe39f65859a74c57b`, идентичный код игровой политики |
| Среда | Linux x86-64, .NET SDK 10.0.401, runtime 10.0.12. Release, DOTNET_PROCESSOR_COUNT=2, DELSK_WORKERS=2 для исследований |

[Исходный план](data/design.json), [измеренные хеши DLL, настроек, архивов и миров](data/manifest.json), [хеши наблюдений и состояний развилок](data/forks.json). Переиспользованы TA, TF, UA, UB, UF, HA, HB, HF. Между исходной точкой E6.A2 и #155 нет отличий в src, config, scenarios и scripts/e63_run.py. Совпали входные SHA, настройки после разрешения, карта, экономический профиль, runtime и t0. На повторе TB совпали configHash, конечные хеши мира и памяти, SHA команд, событий, controllers.json и экономической диагностики. Новая контрольная ветвь B за 6000 тиков закончилась на `80100b98261533d383e2ab9987d5b85618f4b9fb6b90d0119a726c78bdca105d`. Для NF взяты проверенные побайтно пять DLL сборки TF. У архивов и нового кода расчёт показателей выполнен заново по первичным данным.

**Расход составил 119 512 из 120 000 тиков.** Поиск и восстановление границы 4538, продолжения 36 000, повторные префиксы 3974, двенадцать свежих полных городов 72 000, два смешанных по 1500. Неудачных исследовательских прогонов нет. Повторы предсказаний не дублируют исходы. Архивные восемь миров второй раз не запускались. Остаток 488. Взвешенное сравнение на другой карте R6 и длительный горизонт отложены. Короткие тесты, проверки платформы и операции над сохранённым наблюдением учитываются отдельно.

## Воспроизведение

Из корня этой ветки, без запуска симуляций, можно пересчитать контрасты, сверить версии, бюджеты, суммы по местам и пересобрать парные таблицы.

```sh
python3 docs/research/e6-3-1/tools/verify.py
```

Для независимого повторения нужны полная история Git, .NET 10 и Python 3. Запускать в **новом** каталоге за счёт отдельного бюджета. Обе версии стенда используют общий каталог артефактов. Сохраните путь к исходным Normal E6.A2 в OLD. В этой проверке OLD указывал на `/workspace/E6A2/artifacts/e6a2`. Для получения исторических контролей из чистых исходников применяются [команды E6.A2](../e6-a2/EXPERIMENTS.md) и [список миров](../e6-a2/tools/worlds.py). Время, аллокации и DLL при других путях сборки могут отличаться. Строгая проверка NF требует тех же бинарных файлов F, что TF. Отдельная пересборка F должна сопровождаться своей контрольной парой D/B и манифестом.

```sh
ROOT="$PWD"
DATA="$ROOT/artifacts/e631-repeat"
D=docs/research/e6-3-1
mkdir -p "$DATA"
git worktree add --detach "$DATA/v0" 03dc13b6
git worktree add --detach "$DATA/v1" f7ce1feb
cd "$DATA/v0"
dotnet build src/Research.Runner -c Release -m:1 -p:RestoreLockedMode=true
dotnet build tools/E631Study -c Release -m:1 -p:RestoreLockedMode=true
python3 "$D/tools/run.py" "$DATA" pairs
cd "$DATA/v1"
dotnet build src/Research.Runner -c Release -m:1 -p:RestoreLockedMode=true
dotnet build tools/E631Study -c Release -m:1 -p:RestoreLockedMode=true
python3 "$D/tools/run.py" "$DATA" recheck
cp -a "$OLD/copy" "$DATA/copy"
python3 "$D/tools/run.py" "$DATA" worlds
cd "$ROOT"
mkdir -p "$DATA/tables"
python3 "$D/tools/pairs.py" "$DATA" "$DATA/tables"
python3 "$D/tools/report.py" "$DATA" "$OLD" "$DATA/tables"
python3 "$D/tools/export_check.py" "$DATA/M1/run" "$DATA/mixed.zip"
```

Проверка одной добавленной альтернативы H05 и ранга H04 использует реальное наблюдение TB t3700 в локальной модификации. Никаких шагов мира.

```sh
python3 docs/research/e6-a2/tools/snapshot.py "$OLD"
dotnet build tools/E631Study -c Release -m:1 -p:RestoreLockedMode=true
dotnet tools/E631Study/bin/Release/net10.0/E631Study.dll audit "$OLD/TB/snapshot.json"
dotnet tools/E631Study/bin/Release/net10.0/E631Study.dll rank "$OLD/TB/snapshot.json"
```

## Технические проверки

| Проверено локально | Результат |
|---|---|
| Delsk.sln и tools/E631Study, Release locked | Успех, 0 предупреждений и ошибок |
| Адресная .NET регрессия | 132/132, включая 19 новых запусков EconomicPlanningTests. Семь классов перечислены ниже |
| Лаборатория | 207/207 unittest, в том числе 12 DesignTests. Chromium 154 проверил форму, сравнение и восстановление. Интерфейс проверялся без длинного live-запуска |
| Экономический экспорт | [Проверка](tools/export_check.py) на фактическом M1. Целостность ZIP, названия в report.md, шесть идентификаторов и версии в settings.json совпали с resolved-settings |
| Godot 4.7.2 .NET Linux | Debug и ExportRelease. Два AssemblyAudit, в Release отсутствует Debug UI. Импорт 99/99, headless smoke и verify_platform_probe пройдены |
| Воспроизводимость | Сверены 22 строки миров и 147 строк собственников, десять пар с одинаковой границей, повтор при выключенном P, зеркальные места и бюджет |
| За пределами | Полная матрица CI, физические Windows/Android, длинная игра и реальная окупаемость проектов не проверяются локальной сборкой |

```sh
dotnet build Delsk.sln -c Release -m:1 -p:RestoreLockedMode=true
dotnet tests/Simulation.Tests/bin/Release/net10.0/Simulation.Tests.dll -noColor -noLogo -parallelMode none \
  -class Simulation.Tests.EconomicPlanningTests -class Simulation.Tests.EntrepreneurTests \
  -class Simulation.Tests.EnterpriseFlowTests -class Simulation.Tests.EnterpriseReviewTests \
  -class Simulation.Tests.HybridControllerTests -class Simulation.Tests.IndustrialLaborTests \
  -class Simulation.Tests.FreeTradeTests
python3 -m unittest discover -s tests/Research.Lab
python3 scripts/check_research_city_ui.py --chromium "$CHROMIUM" --output artifacts/e631-browser
```

Проверки T01–T32 и T34 привязаны к методам [EconomicPlanningTests](../../../tests/Simulation.Tests/EconomicPlanningTests.cs). T19–20 дополнены реальным маршрутом [EnterpriseFlowTests](../../../tests/Simulation.Tests/EnterpriseFlowTests.cs). T33–35 проверены в [DesignTests](../../../tests/Research.Lab/test_design.py) и Chromium. Проверены неизвестная операция, пустой запас, несовместимые интервалы, конкурирующий комплект, удержание места, срок оплаты, все три порядка, активный шаг после загрузки и отмена при отказе. В смешанном мире копия на t120 дошла до t650 с равными хешами мира и политики, replay команд воспроизвёл мир. Первоначальная тестовая фикстура остановилась на голосовании из-за отсутствовавшего четвёртого контроллера. Исправлен состав фикстуры, правила голосования и пороги CI не менялись.

Для Godot использованы команды подготовки, импорта, повторного использования ресурсов и платформенного сравнения из [platform.yml](../../../.github/workflows/platform.yml). Совпали 62 точки обычной игры, 40 выборов, 120 поддержки, 81 физической автоматизации, 220 торговли и 609 пищевой цепочки. Восстановлены остановленные выборы. Рендеринг и физические устройства по этим проверкам не оцениваются.
