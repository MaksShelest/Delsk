# Передача проекта Delsk

Правила работы — в [AGENTS.md](../AGENTS.md). По таблицам ниже можно найти точку входа для конкретной задачи.
Обзор продукта сверен с `6b924d731616b1f817048ca460d2c9ea1b60119c` 6 декабря 2026 года, Europe/Samara.
Изменения после среза искать по теме в [журнале](DEVELOPMENT_LOG.md) и Git. Дата сверки, известные расхождения и результаты проверок среза приведены в [паспорте актуальности](KNOWLEDGE_STATUS.md).

## Продукт

Delsk — одиночная 3D-игра с видом сверху и общий исследовательский стенд.
Человек и автономные NPC добывают, строят, производят, возят и торгуют в одном мире.
Автор — Шелестов Максим Евгеньевич / SKRAY, репозиторий `MaksShelest/Delsk`.

## Обычная партия на дату сверки

Обычная новая партия собирается в `src/Simulation.Hosting/OrdinaryNewGame.cs` и по умолчанию использует `src/Simulation.Hosting/VNextI6C8DBalanceProfile.cs`.

- [Real Economy v1.1](research/e5-2/README.md) доступен в новой игре и лаборатории наряду с v1. Покупка тележки в автосалоне, стартовое сырьё поступает при вводе предприятия. Серии и ограничения сведены в отчёте E5.2.

- Профиль по умолчанию — `vnext-i6c8d-economic-balance-1`. В настройках новой партии доступен [Real Economy v1](research/e5-1/README.md) с 300 монетами, ставкой 0,15, шагом 0,01 и участком за 360.
- Карты `compact_valley_i6c8c` (Малая долина, 3–10 NPC), `long_tract_v1` (Длинный тракт, 3–10 NPC) и `woodland_region_i6c8c` (Лесной край, 3 NPC).
- В I6-C8D старт 200 монет, ставка 0,15, шаг 0,02, участок 2×3 за 600 монет, одноразовая поддержка первого предприятия.
- Независимые миры в `user://worlds-v1-production-recipes-1` (`src/Simulation.Hosting/SavedWorldStore.cs`).
- Алгоритмические NPC доходят до первого предприятия. Уровни II–V в естественной длинной партии не подтверждены.
- Лаборатория принимает отдельную политику Medium `strategic-medium-v1`. Требования расширения, данные естественной серии и результаты восстановления приведены в [отчёте E3](IMPLEMENTATION_REPORT_E3.md).
- Лаборатория и демонстрация переговоров работают как отдельные режимы.

## Конструктор E4

[Инструкция](RESEARCH_LAB.md#e4--индивидуальные-политики) · [проверки](IMPLEMENTATION_REPORT_E4.md) · [порядок E4 → E5 → E6 → MVP → R4 → R5](ROADMAP.md#очерёдность-после-e3).

Форма города находится в `scripts/research_lab_design.js`. Доступные поля профиля и применение осей — в `scripts/research_design.py`. Очередь передаёт копии в Runner. Персональные настройки применяют `AutonomousRun` и `ResearchActor.Resolve`, связанные параметры мира — `VNextLabEconomyProfile.ResolveCustom`. Контрольные примеры запускает `EconomicBench`. Для продолжения E5 используйте прежние результаты E3 в пределах их протокола.

## Технологии

.NET SDK 10.0.401, `net10.0`, Godot .NET 4.7.2, Python 3.10+ только для лаборатории и проверок.
Ядро: `src/Simulation.Core`. Сессия и сохранения: `src/Simulation.Hosting`. Клиент: `src/Client.Godot`.

## Подсистемы

| Подсистема | Где смотреть |
| --- | --- |
| Тик, команды, бухгалтерия | [SimulationEngine.cs](../src/Simulation.Core/SimulationEngine.cs), [Economy.cs](../src/Simulation.Core/Economy.cs) |
| Профиль обычной партии | [Simulation.Hosting](../src/Simulation.Hosting/), файлы `OrdinaryNewGame.cs` и `VNext*Profile.cs` |
| NPC и локальная модель | [Agents.Algorithmic](../src/Agents.Algorithmic/), [Agents.Llm](../src/Agents.Llm/) |
| Сохранение и миры игрока | [Checkpoint.cs](../src/Simulation.Core/Checkpoint.cs), [CheckpointStore.cs](../src/Simulation.Hosting/CheckpointStore.cs), [SavedWorldStore.cs](../src/Simulation.Hosting/SavedWorldStore.cs) |
| Опыты и обработка данных | [Research.Runner](../src/Research.Runner/), [scenarios/](../scenarios/), [scripts/](../scripts/), [лаборатория](RESEARCH_LAB.md) |
| Клиент | [Client.Godot](../src/Client.Godot/), [Playfield.cs](../src/Client.Godot/Playfield.cs), [оформление и камера](visual/cartoon-refresh/) |

## Где уточнить

| Вопрос | Источник |
| --- | --- |
| Поведение и совместимость | [Спецификация](SPECIFICATION.md), связанный раздел [архитектуры](ARCHITECTURE.md) |
| Решения и планы | Записи KB в [DECISIONS](DECISIONS.md), [ROADMAP](ROADMAP.md) |
| Запуск, сборка и проверки | [Руководство разработчика](DEVELOPMENT_GUIDE.md), [тестирование](TESTING.md), [ручная приёмка I8](I8_MANUAL_TEST_CHECKLIST.md) |
| Результаты конкретной итерации | Запись в [журнале](DEVELOPMENT_LOG.md), связанный PR или датированный отчёт |
