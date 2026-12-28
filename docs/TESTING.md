# Тестирование Delsk

## E6.15 · V17 на P4

[Протокол исследования](research/e6-15/VALIDATION.md) объединяет короткую сверку V14 с архивом H42, проверку смены рецепта после оплаты, двухточечный сбор, обратную загрузку, лимиты обслуживания, опт, ограниченную практику и продолжения сохранений. Фильтры `StableCity`, `ProductionBalance`, `AdvancedChain`, `TwoPhysicalSources`, `IndependentAndCombined` и `MaintenanceRefill` охватывают подготовленные проверки. Команда `python3 scripts/check_research_610.py --v17` проверяет план, ленту, ZIP и загрузку в Chromium. Сценарий 1.20 передаётся в `check_delegation_69.py` для двух языков Godot.

## E6.14 · Баланс и фактическая торговля

[Протокол измерения](research/e6-14/VALIDATION.md) охватывает проверки P5, контрольные точки и разбор старых миров. В чистом окружении `python3 scripts/check_research_610.py --v16` собирает Runner, импортирует план и сверяет восстановление. Подготовленные проверки находятся в ProductionBalanceTests, AdvancedChainTests, CooperationTests и SupplyTests. В обычной части CI долгие сценарии AdvancedChainTests выполняются отдельной группой с исходным пределом 120 секунд. tests/Checks контролирует отсутствие пересечений и пропусков. Подготовленная продажа или демонстрация автоматической заявки не заменяет проверку самостоятельного развития в обычном мире.

## E6.13.1. Кооперация и повтор

`dotnet test tests/Simulation.Tests -c Release --filter 'FullyQualifiedName~CityDevelopmentTests|FullyQualifiedName~AdvancedChainTests'` проверяет в том числе [партии и бюджет](../tests/Simulation.Tests/CooperationTests.cs), повтор из сохранения и оплату технологического комплекта. Веб-проверка поколения выполняется через `python3 scripts/check_research_610.py --v151`. [Команды запуска и контрольные точки](research/e6-13-1/VALIDATION.md) позволяют сверить экономический журнал независимо от CI.

## E6.13. Логистика и выбор V15

Целевой набор `dotnet test tests/Simulation.Tests -c Release --filter 'FullyQualifiedName~CityDevelopmentTests|FullyQualifiedName~SupplyTransportTests|FullyQualifiedName~PortfolioTests'` охватывает оценку времени, допустимость транспорта, поездки, сохранения и повтор. Лаборатория проверяется через `python3 -m unittest discover -s tests/Research.Lab` и `python3 scripts/check_research_610.py --v15`. Для [длинных сравнений](research/e6-13/VALIDATION.md) сохраняйте весь комплект точки восстановления и первичные файлы отдельного мира. Результаты экспериментов не являются порогами CI.

## E6.12. Город 1.18

Запустите `dotnet test tests/Simulation.Tests -c Release --filter CityDevelopmentTests` для общих правил, V14 и восстановления. Класс включён в supply / flow. Браузерная проверка `python3 scripts/check_research_610.py --v14` проверяет план, дневник, экспорт и продолжение. Протоколы и границы доказательств вынесены в [проверки E6.12](research/e6-12/VALIDATION.md).

## E6.11. Планирование и снабжение V13

`dotnet test tests/Simulation.Tests -c Release --filter PortfolioTests` проверяет решения, восстановление плана, повторные рейсы и оплаченный опт. Для записи подготовленных сценариев задайте `DELSK_E611` как путь к отдельному каталогу. В CI класс запускается собственной группой в составе `supply / flow` в обычной и Developer сборках. Лаборатория проверяется через `python3 -m unittest discover -s tests/Research.Lab` и `python3 scripts/check_research_610.py --v13 --output /tmp/delsk-browser-611` в отдельном каталоге. [Протокол и границы доказательства](research/e6-11/VALIDATION.md).

## E6.10. Пересечения, архив, наблюдатель

Целевые классы NonBlockingTrafficTests, SharedFreightTests, ResearchHistoryTests. Для исчерпанной выдачи в пути и подбора объёма при вскрытии упаковки проверяйте SupplyTransportTests и LivingEconomyTests. Защиту запаса и возобновление изношенного цеха проверяют EnterpriseFlowTests, IndustrialProgressionTests и PlantWearTests. Из корня доступны `python3 -m unittest discover -s tests/Research.Lab -p test_diary.py` и `python3 scripts/check_research_610.py --chromium /usr/bin/chromium` с Playwright. Вторая команда создаёт отдельную лабораторию, проверяет импорт плана, открывает дневник во время расчёта, проверяет связи и повторно читает экономический ZIP. Для длинного контроля используйте [протокол E6.10](research/e6-10/README.md).

## E6.9.1. Прогрессия и длинный мир

[Проверки E6.9.1](research/e6-9-1/VALIDATION.md) включают денежную сверку, опыт, сохранение активной перевозки, FAST и SCIENTIFIC и повтор после восстановления. Для долгих запусков проверять в run-progress.json также checkpointFault, checkpointWarning и recoveryFile.tick. Успешный экспорт не гарантирует свежего сохранения. На Long Tract v3 с 200 жителями и десятью V12 в I на 101 при 40 000 тиков сработал лимит распакованного потока формата 4. Последняя доступная точка осталась на 36 000, расчёт дошёл до 50 000. Для повтора с неё нужны части файла и одноимённый снимок экономической диагностики. [Сводка по новым городам](research/e6-9-1/data/recovery.csv).

## E6.8.1. V10, время и оплата активной работы

[Проверки E6.8.1](research/e6-8-1/VALIDATION.md) охватывают V9E из базовой ветки, совпадение FAST и SCIENTIFIC, обработку контрольных точек, воспроизведение, сбыт и самовывоз. ProductionPlannerTests входит в набор снабжения. При изменении условий составного заказа проверяйте публичность объявленной детали и оплату только после полной поставки. Команда `python3 scripts/check_research_679.py --production` проверяет план V10 в браузере.

## E6.7.12. Автономное снабжение и подготовленный старт

В [протоколе](research/e6-7-12/EXPERIMENTS.md) приведены запуски V9 и V9E, сверка чекпоинтов и шесть производственных опытов с тарой. Проверка `python3 scripts/check_research_679.py --integrated` использует Chromium. В наборе `supply` отдельная группа IntegratedSupplyTests проверяет открытое производство, начальные активы, возврат из терминала и три источника тары. IntegratedKitTests отдельно проверяет расчёт по комплекту после поставки первого партнёра.

## E6.7.11. Самовывоз, рейсы, упаковка и обслуживание

[Протокол снабжения](research/e6-7-11/PROTOCOL.md) описывает отдельные обязательные разделы Release и Developer с ключом `--suite supply`, проверку интерфейса в Godot, Chromium и контроль обычных миров. Сборка не меняет лимиты ранее существовавших проверок. Целостность записей и хеши проверяются в `SupplyTests`, `SupplyTransportTests` и `PlantWearTests`.

## E6.7.8. Расчёт отраслей, спроса и инвестиционных решений

[Протокол E6.7.8](research/e6-7-8/PROTOCOL.md) разделяет пересчёт таблиц, аудит архива и отдельную серию игровых запусков. Для работы без тиков используйте зависимости из tools/E678/requirements.txt, затем `python3 -m unittest discover -s tools/E678 -p 'test_*.py'` и `python3 tools/E678/run.py --check`. Состав CI и лабораторный профиль сохранены.

## E6.7.7. Физические цепочки и добровольность обмена

[Протокол E6.7.7](research/e6-7-7/PROTOCOL.md) отделяет повтор D, обычный город с вмешательством и подготовленные опыты. Сверяйте общий префикс, моменты оплаты и остатки обеих сторон. В G4 два исходных отказа MoveTo/NoPath при подходе к разгружаемому магазину на тике 202. Ограниченный повтор в исследовательском клиенте позволил завершить маршрут, причина в Core отдельно не локализована. В R4 проверить наличие у дилера и найм водителя до сравнения оборота.

## E6.7.6. Экономика, очередь заявок и решения V9

В Release проверьте ConsumerMarketTests, IncomeTaxTests и EnterpriseTests вместе с группами CITY, INDUSTRY, PRODUCTION_FLOW. Запустите unittest для tests/Research.Lab и tests/Checks. В [протоколе](research/e6-7-6/README.md) описаны каталоги, сверка чеков и товаров, старый и новый ZIP, режимы, контроль памяти и продолжение из 5000. Отдельно проверяйте ограничения выбора и исполненные сделки. В [планах A–F](research/e6-7-6/OWNER.md) 60 тысяч тиков, для браузерной приёмки достаточно импорта и запуска укороченных копий.

## E6.7.5. Два режима и проверка платежей

В Release выполните группу -city из scripts/test_partitions.py, проверки восстановления, свободной торговли и профилей. ResearchModeTests принудительно считает канон каждого тика вне таймера. ConsumerMarketTests покрывает неделимость, дефицит, конкуренцию, проводки, окно наблюдений и воспроизводимость. В tests/Research.Lab также проверяются каналы, формы и режимы. [Метод парных сверок и обнаруженные дефекты](research/e6-7-5/README.md).

Для Chromium запустите `python scripts/check_research_675.py --live`. Длинные планы только импортируются. Выполняются три коротких мира FAST и один SCIENTIFIC, включая копию D E6.7.6. Восстановление при смене порта, выдачу материалов и паузу проверяет `python scripts/check_research_674.py --live --output artifacts/lab-674`. Для прежних шаблонов используйте check_research_city_ui.py без --live.

## Производительность и выдача результатов E6.7.4

[Измерения и воспроизведение](research/e6-7-4/README.md) охватывают одинаковые Release-сценарии, каждый тик, архивы, восстановление и память. ResearchHistoryTests проверяет совместимость байтов. В набор лаборатории входит test_export_jobs.py. Дополнительный локальный прогон scripts/check_research_674.py проверяет закрепления, смену порта, потерю связи и выдачу материалов в Chromium. Флаг --live добавляет короткое исследование с паузой.

## Экономика 1.12 и время пути

[Протокол E6.7.3](research/e6-7-3/REPRODUCE.md) содержит состав проверок, отказы и воспроизведение. Часть -city включает CityMovementTests, IncomeTaxTests, SellerChoiceTests и LivingCityTests. Отдельно проверяются [экспорты](../tests/Research.Lab/test_households.py), импорт в Chromium, совпадение исходных назначений и восстановление D42. Для проверки планов на 60 000 без симуляции после сборки Release выполнить python3 -B docs/research/e6-7-3/tools/validate_plans.py.

## Предприятие V8

[EnterpriseTests](../tests/Simulation.Tests/EnterpriseTests.cs) проверяет полный выход с чеком, физическую выдачу после смены плана, комплектность входа, повтор опыта, ротацию, перевозку двух товаров и сохранение контроллера. [Методика E6.7.2](research/e6-7-2/README.md) отделяет эти сценарии от парных миров. Проверка готовых агрегатов без тиков — `python3 docs/research/e6-7-2/tools/summary.py --check`. Файлы resume.py, archives.py и ablation.py запускают дополнительные тики.

## Адаптивная торговля V7

[Методика E6.7.1](research/e6-7-1/README.md) содержит результаты и ограничения. Класс AdaptiveCommerceTests проверяет физическое выполнение и восстановление совмещённого рейса, файл tests/Research.Lab/test_commerce.py проверяет экспорт. Для явной резервной копии на сохранённой серии запустить tools/backup.py из каталога исследования с аргументами каталога runs и нового пути результата. Тест продолжает F73129 на 100 тиков.


Срез документации: 6 декабря 2026 года, Europe/Samara, код `6b924d731616b1f817048ca460d2c9ea1b60119c`.

**Проверка E6.A на `071953a`.** Зафиксированы [отказ сохранения после смены рецепта](research/e6-a/CORE_INVARIANTS.md) и [ограничения сверок ZIP, публичной занятости и конечного потребления](research/e6-a/METRICS_AUDIT.md). [Условия воспроизведения и результаты проверок](research/e6-a/REPRODUCIBILITY.md).

## Что есть

| Набор | Где | Что закрывает |
| --- | --- | --- |
| xUnit | `tests/Simulation.Tests` | Правила, деньги, труд, рынок, логистику, сохранения, NPC, профили, клиентские проекции, которые можно проверить без окна |
| Пробы разработчика | `tests/Simulation.Tests/Developer` | Режим бога и журнал. В обычный Release не входят |
| Python unittest | `tests/Checks`, `tests/Research.Lab` | Границы CI, очередь лаборатории |
| Скрипты `scripts/check_*.py` | корень `scripts/` | Headless-прогоны, карты, обычная партия, дороги, услуги, аудиты |
| Godot | `.github/workflows/platform.yml` и профильные native-пробы | Окно, хеши кадров, RU/EN. Software GL |
| Лаборатория | `scripts/research_lab.py` | Очередь опытов, не вторая экономика |

В каталоге `tests/` на этом срезе 1164 атрибута `[Fact]` или `[Theory]`. Теория порождает несколько случаев. Число 694 из старого README — исторический срез и его не использовать как текущий размер набора.

Тесты смысла, а не заглушки: деньги, товар, численность, сроки, приватность, replay и dedup. Подготовленный мир с деньгами и готовым цехом помечен сценарием и не доказывает естественный старт.

## Команды

Быстрый набор ядра после сборки Release:

```sh
dotnet test tests/Simulation.Tests/Simulation.Tests.csproj -c Release --no-build --no-restore
```

Альтернатива, которой пользовались в облаке без MTP: запуск собранной сборки тестов напрямую.

```sh
dotnet tests/Simulation.Tests/bin/Release/net10.0/Simulation.Tests.dll --noColor --noLogo
```

Точное имя флагов runner зависит от Microsoft.Testing.Platform (`global.json`). Если флаг отклонён, смотреть `dotnet <dll> --help` и не подменять результат.

Полный headless-контур CI толстый. Его фазы и пределы задаёт `.github/workflows/core.yml`: Python 3.12, SDK 10.0.401, `scripts/run_check.py` с жёстким таймаутом. Пример фазы тестов прежнего набора:

```sh
python3 scripts/check_headless.py --phase tests --suite previous --output artifacts/unit
```

Предел этой фазы в workflow — 780 секунд. Его не увеличивать в workflow, чтобы прогон стал зелёным.

Каталог и баланс без мира:

```sh
python3 scripts/extract_vnext_catalog.py --check
python3 scripts/extract_vnext_balance.py --check
```

Независимая проверка уже записанного экспорта, если установлен Python:

```sh
python3 scripts/verify_results.py artifacts/<run>
```

Скрипт читает выгрузки. Он не заменяет Core.

## Проверки R3

```sh
dotnet test tests/Simulation.Tests -c Release --filter 'FullyQualifiedName~OpenAiAdapter|FullyQualifiedName~OllamaAdapter|FullyQualifiedName~HybridController|FullyQualifiedName~ModelRuntime|FullyQualifiedName~BallotModel|FullyQualifiedName~HiringHoldout'
python3 -m unittest discover -s tests/Research.Lab
python3 scripts/check_ordinary_game.py --output artifacts/ordinary-r3 --voting-check
```

Контролируемый HTTP-обработчик проверяет запрос, парсер и сбои транспорта. Для живой приёмки нужны три запуска из [отчёта R3](IMPLEMENTATION_REPORT_R3.md) с уже работающим локальным llama.cpp. Проверка применения решения требует принятых команд в `model-study.json`. Повтор recorded commands запускается без провайдера.

## Проверки R3.1

```sh
dotnet test tests/Simulation.Tests -c Release --filter 'FullyQualifiedName~ModelLifecycle|FullyQualifiedName~ModelRuntime|FullyQualifiedName~OllamaAdapter|FullyQualifiedName~OpenAiAdapter'
python3 -m unittest discover -s tests/Research.Lab
python3 scripts/check_ordinary_game.py --output artifacts/ordinary-r31 --voting-check
python3 scripts/build_developer_client.py --output artifacts/developer-r31 --with-lab
```

Просмотр проверяется по совпадению `DELSK_INSPECTION_OPEN` и `DELSK_INSPECTION_CLOSE`, неизменности файлов, движению камеры и отсутствию запросов модели. Модели тестируются контролируемым транспортом. Реальную VRAM измеряет владелец. [Инструкция R3.1](IMPLEMENTATION_REPORT_R3_1.md)

## Что покрывают обязательные job Core

Файл `.github/workflows/core.yml` на pull request и на push в `master`.
Среди job: `unit`, `core`, дороги, флот, производство, developer, счета, услуги, городской UI, NPC, исследования H1, `verify`, компактный H3, движение I1, управление I2, дорожные работы I3, техника I4, лаборатория Windows.

`verify` зависит от успешных обязательных частей. Concurrency привязана к номеру PR или к ref, чтобы push и PR не гасили друг друга одним ключом.

`.github/workflows/platform.yml` — Godot на pull request.
Отдельные workflow H1, H2 и H3 — исследовательские очереди. Их зелёный статус не заменяет игровой набор.

## Регрессии, которые легко сломать

- Старый checkpoint другой схемы открывается отказом, а не перезаписью.
- Обычный профиль новых карт остаётся `vnext-i6c8d-economic-balance-1`, ставка 15 minor, шаг 2.
- Грант провинции одноразовый и не тратит стартовые 200 монет на покрытый пакет.
- Субсидированный товар не продаётся в обход (`SubsidizedGoods`).
- Чужое наблюдение не содержит чужих запасов и секретных договоров.
- Release не содержит `Simulation.Developer`.
- Replay и load дают один хеш мира на проверенном отрезке. Память контроллера совпадает у load и непрерывного хода, а не у голого replay.
- Демонстрация `negotiation-demo` доходит до t105 с договором и физической поставкой (`scripts/verify_negotiation_demo.py`).

## Ручные проверки

Перед выпуском окна, когда появится отдельная задача на приёмку:

- Обычный старт Малой долины и Лесного края, 200 монет, поддержка, первый цех, сохранение, «Мои миры», продолжение.
- Пауза, потеря фокуса, выход без догонки тиков.
- RU и EN, ширина около 1100×720 и узкое окно планшета.
- Демонстрация сделки из меню.
- Физические Windows и Android по `docs/I8_MANUAL_TEST_CHECKLIST.md`.

Linux в виртуальной машине эти пункты не закрывает.

## Ограничения известных прогонов

Их не пересказывать как новый прогон.

- I8: 16 управляемых стартов до t1200, NPC до t720 и продолжения Лесного края. Уровни II–V не достигнуты.
- I9: матрица до t720 и продолжения до t3600. Модернизация в этих партиях не наступила.
- I10: пять партий до t10 000 и нативное окно Linux до короткой перемотки. Полный горизонт 10 000 в окне Godot не прогонялся, его прошёл headless runner с тем же Core.
- Лаборатория найма: короткие парные прогоны экспериментальных профилей до t1200.
- Демонстрация переговоров: фиксированный сценарий до t105.
- Полный последовательный xUnit в заметках I8 достигал предела 780 секунд. Это не повод ослабить набор.

## Результаты этого прохода документации

6 декабря 2026 года, Europe/Samara, в среде без `dotnet` и без Godot:

| Команда | Результат |
| --- | --- |
| `python3 scripts/extract_vnext_catalog.py --check` | код 0 |
| `python3 scripts/extract_vnext_balance.py --check` | код 0 |
| сборка `Delsk.sln` | не запускалась: `dotnet` не установлен |
| xUnit | не запускался |
| Godot | не запускался |

Эти две проверки Python подтверждают воспроизводимость извлечения каталога и баланса B1 из исходных таблиц. Они не подтверждают игровую партию, окно и сохранения.
