# Передача проекта Delsk

Правила работы — в [AGENTS.md](../AGENTS.md). По таблицам ниже можно найти точку входа для конкретной задачи.
Обзор продукта сверен с `6b924d731616b1f817048ca460d2c9ea1b60119c` 6 декабря 2026 года, Europe/Samara.
Изменения после среза искать по теме в [журнале](DEVELOPMENT_LOG.md) и Git. Дата сверки, известные расхождения и результаты проверок среза приведены в [паспорте актуальности](KNOWLEDGE_STATUS.md).

[E6.7.10](research/e6-7-10/README.md) добавляет исследовательский профиль `real-economy-v1-15-trade`. Правила задаёт [TradeEconomy](../src/Simulation.Hosting/TradeEconomy.cs), расчёты выполняют [Institutions](../src/Simulation.Core/Institutions.cs) и [IndustrialExchange](../src/Simulation.Core/IndustrialExchange.cs), сверку оборота ведёт [TradeReport](../src/Research.Runner/TradeReport.cs). Для опыта с готовыми линиями нужен Debug Developer. Публичные заказы видны в планшете города и в проекции лавок. Стратегия V9 прежняя.

В [E6.7.9](research/e6-7-9/README.md) появилась выбираемая экономика 1.15. Игра остаётся на 1.8, лаборатория на 1.14 и V9. До E6.7.10 изучите [сравнение девяти миров](research/e6-7-9/RESULTS.md) и раздел передачи. Главные ограничения — снабжение и высокая зависимость от импорта. Баланс не утверждён.

В [E6.7.8](research/e6-7-8/README.md) проверены стимулы 1.14 и изолированные варианты 1.15. Перед разработкой V10 прочитайте [ответы владельцу](research/e6-7-8/RECOMMENDATIONS.md), [план E6.7.9](research/e6-7-8/NEXT_ITERATION.md) и [регламент пересчёта](research/e6-7-8/PROTOCOL.md). Кандидат остаётся вне каталога экономик.

Исследование [E6.7.7](research/e6-7-7/README.md) от #166 проверяет экономическую реализуемость без изменения игры. Начните со [сравнения обычных городов](research/e6-7-7/CITY.md), [развилки V9](research/e6-7-7/V9.md) и [протокола](research/e6-7-7/PROTOCOL.md). Изолированный [стенд](../tools/E677/) не подключён к основной сборке.

Предыдущий этап [E6.7.6](research/e6-7-6/README.md) от #165. Для новой лабораторной формы используются 1.14 и V9. Начните с [сравнения четырёх вариантов](research/e6-7-6/ECONOMY_RESULTS.md), [аудита решений](research/e6-7-6/DECISION_AUDIT.md) и [плана D для владельца](research/e6-7-6/OWNER.md). Проверка [логистики](research/e6-7-6/LOGISTICS.md) продолжена в [опытах S4](research/e6-7-7/EXPERIMENTS.md). [Контроль режимов E6.7.5](research/e6-7-5/PERFORMANCE.md) остаётся доступен.

Предыдущий этап [E6.7.3](research/e6-7-3/README.md) от #162. В лаборатории отдельно выбираются [1.12 и скорость](research/e6-7-3/MODEL.md). До смены параметров по умолчанию сверить [результаты](research/e6-7-3/RESULTS.md), [планы для владельца](research/e6-7-3/REPRODUCE.md) и [профиль затрат](research/e6-7-3/data/profile.csv).

Этап [E6.7.2](research/e6-7-2/README.md) от #161. V8 экспериментальна. Сначала сверить [диагностику случая №5](research/e6-7-2/DIAGNOSIS.md), [пары и регрессии](research/e6-7-2/RESULTS.md), [примеры](research/e6-7-2/CASES.md) и [длинный план для владельца](research/e6-7-2/OWNER.md). Архив ee9dc45383 был недоступен.

Предыдущий этап [E6.7.1](research/e6-7-1/README.md) от #160. V7 доступна в лаборатории по выбору. См. [парные измерения](research/e6-7-1/RESULTS.md), [примеры](research/e6-7-1/CASES.md) и [конфигурацию длинной проверки](research/e6-7-1/OWNER.md). По умолчанию остаются V5 и 1.10. Клиент не переключался.

Предыдущий этап [E6.7](research/e6-7/IMPLEMENTATION_REPORT.md) от #159. Сначала сверить [сравнение](research/e6-7/ECONOMIC_COMPARISON.md), [исполнение](research/e6-7/CATALOG_AND_PREORDERS.md) и [планы владельца](research/e6-7/NEXT_STEPS.md). Команда проверки без прогона `python3 docs/research/e6-7/tools/verify.py`. V6 доступна по выбору.

Предыдущий этап [E6.6](research/e6-6/IMPLEMENTATION_REPORT.md) от #158. Выбор 1.11 явный. Новые планы по умолчанию сохраняют 1.10 и V5, обычная игра 1.8. Сначала сверить [факторы и отложенные пары](research/e6-6/ECONOMIC_COMPARISON.md), [узкие места](research/e6-6/PRODUCTION_BOTTLENECKS.md) и [два длинных плана](research/e6-6/NEXT_STEPS.md). Команда проверки таблиц `python3 docs/research/e6-6/tools/verify.py`. [Пересчёт себестоимости](research/e6-6/BALANCE_TOOL.md) не требует прогона.

В [E6.5](research/e6-5/IMPLEMENTATION_REPORT.md) от #157 см. [путь чека](research/e6-5/INTERNAL_MARKET.md), [пробы](research/e6-5/MARKET_EXPERIMENTS.md) и [контрольную пару](research/e6-5/ECONOMIC_COMPARISON.md). Проверка прежних CSV через `python3 docs/research/e6-5/tools/verify.py --followup`.

Для [E6.4](research/e6-4/IMPLEMENTATION_REPORT.md) от #156 начните со [сравнения](research/e6-4/ECONOMIC_COMPARISON.md), [отказов лавок](research/e6-4/LOCAL_MARKET_DIAGNOSTICS.md) и [проверки по сохранённым данным](research/e6-4/tools/verify.py). [Прежний контроль владельца](research/e6-4/NEXT_STEPS.md).

Для [E6.3.1.1](research/e6-3-1-1/README.md) начните с [времени вложения](research/e6-3-1-1/INVESTMENT_DECISIONS.md), [источников сырья](research/e6-3-1-1/RECIPE_ECONOMICS.md) и [решений о рейсе](research/e6-3-1-1/PLANNER_CALIBRATION.md). `V2R6311` доступен индивидуально. [Парный опыт с V2 E6.3](research/e6-3-1-1/NEXT_STEPS.md) нужен для контроля медианы, небольших предприятий и долгой окупаемости.

В [E6.3.1](research/e6-3-1/README.md) направление B принято владельцем. V1 остаётся основным, V2 E6.3 доступен отдельно, планирование экспериментальное. Входы — [составитель расписаний](../src/Agents.Algorithmic/EntrepreneurV2/Planning/OrderPlanner.cs), [память проектов](../src/Agents.Algorithmic/EntrepreneurV2/Planning/EconomicHistory.cs), [парные наблюдения](research/e6-3-1/DECISION_CASES.md) и [следующий контроль](research/e6-3-1/NEXT_STEPS.md). Историческое [исследование E6.A2](research/e6-a2/README.md) сохранено. Исчезновение автоматической добычи и эффект F на общей базе разобраны в E6.3.1.1.

В [E6.3](research/e6-3/README.md) V1 остаётся основным. Для диагностики V2 начните с [сроков снабжения](../src/Agents.Algorithmic/EntrepreneurV2/Flow.cs), [маршрутов](../src/Agents.Algorithmic/EntrepreneurV2/Freight.cs) и [случаев с ID команд](research/e6-3/DECISION_CASES.md). Матрица измерена до финальной защиты от циклической смены рецепта. Её проверяют развилки F1/F2. [Оставшиеся задачи](research/e6-3/NEXT_STEPS.md) включают проверку новой партии и снабжения удалённой техники.

[E6.2](research/e6-2/README.md) добавляет Algorithmic V2 по выбору. Начните с [EntrepreneurController](../src/Agents.Algorithmic/EntrepreneurV2/EntrepreneurController.cs), [запуска](RESEARCH_LAB.md) и [разбора остановок](research/e6-2/DECISION_CASES.md). V1 остаётся основным. В E6.3 проверить снабжение и работу терминала, затем повторить парные исследования с последними изменениями.

Для длинного Normal см. [E6.1.1](research/e6-1-1/README.md). Индекс решений читает scripts/research_decision_archive.py. Восстановление требует манифеста, соседнего каталога .parts и соответствующего файла экономики. Инспекция переносится отдельно. Фактически проверено 50 000 тиков. [Решение о V1 и V2](DECISIONS.md#npc-v1-и-v2) и [оставшиеся задачи аудита](ROADMAP.md) обновлены в E6.2.

Длительные исследования E6.1 собраны в [указателе](research/e6-1/README.md). Там описаны конверт сохранения 3, границы экономических таблиц, проверки повторов и оставшиеся ограничения для 100 тысяч тиков.

## Продукт

Delsk — одиночная 3D-игра с видом сверху и общий исследовательский стенд.
Человек и автономные NPC добывают, строят, производят, возят и торгуют в одном мире.
Автор — Шелестов Максим Евгеньевич / SKRAY, репозиторий `MaksShelest/Delsk`.

## Обычная партия после E5.5

Чистый старт в клиенте и лаборатории использует [Длинный тракт v3](research/e5-5/roads.md), 120 × 28, и [Real Economy v1.8](research/e6-0/README.md). Фабрика `OrdinaryNewGame.Resolve` принимает уже выбранные карту и профиль. В [общем каталоге](../config/vnext/economy-catalog.json) одна выпущенная версия отмечена как `current`. Старый ключ лаборатории `ordinary-current` по-прежнему означает I6-C8D.

- Для проверки [новых команд и обучения](ux/e5-5/UX_AUDIT.md) начать новую партию. Спрос жителей и помощь описаны в [разборе бюджета](research/e5-5/population.md), серии и экспорт — в [лаборатории](research/e5-5/lab.md).
- Вручную можно выбрать Малую долину, первую версию Длинного тракта или Лесной край. На первых двух и на новой карте доступны 3–10 NPC. На Лесном крае — 3 NPC.
- В [E5.3](research/e5-3/README.md) описаны контроль конфликтов, подготовленные сцены, исследования, диагностика и границы проверок. См. также [галерею оформления](visual/cartoon-2/README.md).
- В 1.2 население нового мира составляет восемь человек на участника. Штат задаёт рецепт. Оплаченные смены, удержание и вакансии отдельно видны в [диагностике](research/e5-4/metrics.md). [Расчёт решений NPC](research/e5-4/strategy.md) использует доступное наблюдение. Новая форма в [лаборатории](research/e5-4/lab.md) начинает с 10 000 тиков.
- См. [аудит обычной игры](ux/e5-4/UX_AUDIT.md) и [девять глав обучения](ux/e5-4/tutorial.md). Состояние подсказок отделено от команд и экономики.
- В v1.1–1.8 на старте 300 монет. Ручную тележку продаёт автосалон. В 1.6–1.8 дистанционно оплаченная тележка ждёт у входа. За лавочки отвечают `Retail` и `ShopTablet`, за рейсы — `Itineraries`, `ItineraryWork` и `TruckPlanner`, за экономический ZIP — `research_analysis.economic_package`. Стартовое сырьё поступает при вводе предприятия.
- В 1.8 пороги отправления задаёт `DispatchPolicy`. Начните с `FreeTradeTests` для воспроизведения рейсов и очереди. Решения NPC находятся в `Automation.cs`, `IndustrialPlanning.cs` и `HybridStrategy.cs`. Данные попытки для двух панелей лаборатории читает `research_automation.py`. Сводка и ограничения измерений приведены в [отчёте E6.0](research/e6-0/README.md).
- В I6-C8D старт 200 монет, ставка 0,15, шаг 0,02, участок 2×3 за 600 монет, одноразовая поддержка первого предприятия.
- Независимые миры в `user://worlds-v1-production-recipes-1` (`src/Simulation.Hosting/SavedWorldStore.cs`).
- Алгоритмические NPC доходят до первого предприятия. В E5.2 зафиксированы уровни до III в завершённых партиях, IV наблюдался в прерванном прогоне. Дальнейшие результаты приведены в [E5.3](research/e5-3/README.md) и [E5.4](research/e5-4/README.md).
- Лаборатория принимает отдельную политику Medium `strategic-medium-v1`. Требования расширения, данные естественной серии и результаты восстановления приведены в [отчёте E3](IMPLEMENTATION_REPORT_E3.md).
- Лаборатория и демонстрация переговоров работают как отдельные режимы.

## Конструктор E4

[Инструкция](RESEARCH_LAB.md#e4--индивидуальные-политики) · [проверки](IMPLEMENTATION_REPORT_E4.md) · [порядок E4 → E5 → E6 → MVP → R4 → R5](ROADMAP.md#очерёдность-после-e3).

Форма города находится в `scripts/research_lab_design.js`. Доступные поля профиля и применение осей — в `scripts/research_design.py`. Очередь передаёт копии в Runner. Персональные настройки применяют `AutonomousRun` и `ResearchActor.Resolve`, связанные параметры мира — `VNextLabEconomyProfile.ResolveCustom`. Контрольные примеры запускает `EconomicBench`. Для продолжения E5 используйте прежние результаты E3 в пределах их протокола.

## Технологии

.NET SDK 10.0.401, `net10.0`, Godot .NET 4.7.2, Python 3.10+ только для лаборатории и проверок.
Ядро: `src/Simulation.Core`. Сессия и сохранения: `src/Simulation.Hosting`. Клиент: `src/Client.Godot`.

## Подсистемы

[E6.12](research/e6-12/README.md) добавляет [экономику 1.18](../src/Simulation.Hosting/GrowingCityEconomy.cs) на P4 и [поколение V14](../src/Agents.Algorithmic/EntrepreneurV2/Planning/ExistingCapacity.cs). См. [миграцию](research/e6-12/MIGRATION.md), [лавки](research/e6-12/RETAIL.md), [сценарии](research/e6-12/VALIDATION.md), [результаты](research/e6-12/RESULTS.md) и [план](research/e6-12/lab.json).

[E6.10](research/e6-10/README.md) сохраняет параметры 1.17 и V12 и меняет движение новых городов. Для повторения используйте [план на 70 000 тиков](research/e6-10/lab.json) и инструкцию [переноса контрольных точек](research/e6-10/CHECKPOINTS.md). В [итогах](research/e6-10/RESULTS.md) сопоставлены контроль и исправления. В [разборе простоев](research/e6-10/NPC_INACTIVITY.md) указаны конкретные рейсы, цеха, складские остатки и причины выбора по дневнику.

[E6.9.1](research/e6-9-1/README.md) продолжает [E6.9](research/e6-9/README.md) на базе автоматического снабжения. Экспериментальную 1.17 задаёт [IndustrialEconomy](../src/Simulation.Hosting/IndustrialEconomy.cs), начисление опыта проверяет [Core](../src/Simulation.Core/IndustrialExperience.cs). Для смены направления, уровня или технологии в V12 см. [Growth](../src/Agents.Algorithmic/EntrepreneurV2/Planning/Growth.cs). [Фактические результаты](research/e6-9-1/RESULTS.md), [проверки](research/e6-9-1/VALIDATION.md) и [дальнейшие опыты](research/e6-9-1/NEXT_ITERATION.md) разделяют доходность по смете, сделки и возврат вложений. Для 50 000 тиков учтите предел контрольной точки.

[E6.8.1](research/e6-8-1/README.md) проверяет V10 на 1.15 со снабжением. Воспроизводимый контроль A взят из результата #171. Применяйте [парные сравнения](research/e6-8-1/TABLES.md) и различайте естественный старт, подготовленные города H и I и отдельную постановку с двумя производителями комплекта. Экспериментальные параметры не выбраны по умолчанию. [Оставшаяся работа](research/e6-8-1/NEXT_ITERATION.md).

[E6.7.12](research/e6-7-12/README.md) продолжает проверку поставок с V9E и разными начальными активами. Для воспроизведения см. [очередь и восстановление](research/e6-7-12/EXPERIMENTS.md). Перед следующей адаптацией изучите [ограничения](research/e6-7-12/LIMITATIONS.md).

В [E6.7.11](research/e6-7-11/README.md) для профиля `real-economy-v1-15-supply` используйте `SupplyEconomy`, `Wholesale`, `RoutePurchasing`, `PlantWear` и `Packaging`. Планшет и транспорт используют те же команды, что и контроллер. Результаты симуляций и [план для E6.7.12](research/e6-7-11/RESULTS.md#для-e6712) разделяют назначенные владельцем операции и стратегию V9.


| Подсистема | Где смотреть |
| --- | --- |
| Тик, команды, бухгалтерия | [SimulationEngine.cs](../src/Simulation.Core/SimulationEngine.cs), [Economy.cs](../src/Simulation.Core/Economy.cs) |
| Профиль обычной партии | [Simulation.Hosting](../src/Simulation.Hosting/), файлы `OrdinaryNewGame.cs` и `VNext*Profile.cs` |
| NPC и локальная модель | [Agents.Algorithmic](../src/Agents.Algorithmic/), [Agents.Llm](../src/Agents.Llm/) |
| Сохранение и миры игрока | [Checkpoint.cs](../src/Simulation.Core/Checkpoint.cs), [CheckpointStore.cs](../src/Simulation.Hosting/CheckpointStore.cs), [SavedWorldStore.cs](../src/Simulation.Hosting/SavedWorldStore.cs) |
| E6.18, выбор между V18 и V19, профили 1.21 и 1.22 | [Итог и границы проверки](research/e6-18/OWNER.md) · [Измерения и планы](research/e6-18/REVIEW.md) |
| Опыты и обработка данных | [Research.Runner](../src/Research.Runner/), [scenarios/](../scenarios/), [scripts/](../scripts/), [лаборатория](RESEARCH_LAB.md) |
| Клиент | [Client.Godot](../src/Client.Godot/), [Playfield.cs](../src/Client.Godot/Playfield.cs), [оформление и камера](visual/cartoon-refresh/) |

## Где уточнить

| Вопрос | Источник |
| --- | --- |
| Поведение и совместимость | [Спецификация](SPECIFICATION.md), связанный раздел [архитектуры](ARCHITECTURE.md) |
| Решения и планы | Записи KB в [DECISIONS](DECISIONS.md), [ROADMAP](ROADMAP.md) |
| Запуск, сборка и проверки | [Руководство разработчика](DEVELOPMENT_GUIDE.md), [тестирование](TESTING.md), [ручная приёмка I8](I8_MANUAL_TEST_CHECKLIST.md) |
| Результаты конкретной итерации | Запись в [журнале](DEVELOPMENT_LOG.md), связанный PR или датированный отчёт |
