# Передача проекта Delsk

Дата передачи: 6 декабря 2026 года, Europe/Samara.
Код сверен с `6b924d731616b1f817048ca460d2c9ea1b60119c` на `master`.
Этот документ не меняет поведение игры. Релизного тега нет.

## Продукт

Delsk — одиночная 3D-игра с видом сверху и общий исследовательский стенд.
Человек и автономные NPC добывают, строят, производят, возят и торгуют в одном мире.
Автор — Шелестов Максим Евгеньевич / SKRAY, репозиторий `MaksShelest/Delsk`.

## Текущее состояние

Обычная новая партия собирается в `src/Simulation.Hosting/OrdinaryNewGame.cs` и профиле `src/Simulation.Hosting/VNextI6C8DBalanceProfile.cs`.

- Профиль `vnext-i6c8d-economic-balance-1`.
- Карты `compact_valley_i6c8c` (Малая долина, 3–10 NPC) и `woodland_region_i6c8c` (Лесной край, 3 NPC).
- Старт 200 монет, ставка 0,15, шаг 0,02, участок 2×3 за 600 монет, одноразовая поддержка первого предприятия.
- Независимые миры в `user://worlds-v1-production-recipes-1` (`src/Simulation.Hosting/SavedWorldStore.cs`).
- Алгоритмические NPC доходят до первого предприятия. Уровни II–V в естественной длинной партии не подтверждены.
- Лаборатория и демонстрация переговоров работают как отдельные режимы.

## Технологии

.NET SDK 10.0.401, `net10.0`, Godot .NET 4.7.2, Python 3.10+ только для лаборатории и проверок.
Ядро: `src/Simulation.Core`. Сессия и сохранения: `src/Simulation.Hosting`. Клиент: `src/Client.Godot`.

## Подсистемы

| Подсистема | Где смотреть |
| --- | --- |
| Тик, команды, бухгалтерия | `src/Simulation.Core/SimulationEngine.cs`, `Economy.cs` |
| Профиль обычной партии | `VNextI6C8DBalanceProfile.cs` и цепочка `VNext*Profile.cs` |
| NPC | `src/Agents.Algorithmic` |
| Локальная модель | `src/Agents.Llm` |
| Сохранение | `CheckpointStore.cs`, `Checkpoint.cs` |
| Миры игрока | `SavedWorldStore.cs`, `Playfield.cs` |
| Опыты | `scripts/research_lab.py`, `docs/RESEARCH_LAB.md` |
| Клиент | `src/Client.Godot` |

## Последние слитые изменения

По `git log` на базовом коммите, новые сверху:

- PR #116 — оконная демонстрация переговоров и поставки.
- PR #115 — профили лаборатории и исследование скрытого найма.
- PR #114 — автономная перемотка и лаборатория I10.
- PR #113 — походка и выбор участка NPC, I9.
- PR #112 — приёмка I8 и прогноз Hard для одноразовой поддержки.
- PR #111 — независимые сохранения I7.

## Ограничения

- Windows EXE на машине владельца и физический Android не приняты этим проходом и не закрыты последними отчётами как устройства.
- Живая локальная модель на ПК владельца не заменяет алгоритмический режим и не доказала преимущество.
- Длинные партии 4–35 часов и окупаемость дорог и техники остаются открытыми.
- Старые документы в `docs/` часто называют себя актуальными на октябрь 2026 года. Для статуса смотреть этот файл и `docs/KNOWLEDGE_STATUS.md`.
- В среде актуализации 6 декабря 2026 не были установлены `dotnet` и Godot. Сборка и xUnit здесь не запускались. Проверки каталога и баланса Python завершились с кодом 0.

## Незавершённое и ближайшие приоритеты

Смотреть `docs/ROADMAP.md`. Ближайшее по подтверждённым открытым вопросам I8: естественная прогрессия уровней II–V, приёмка на устройствах владельца, длинные сохранения, читаемый маршрут новичка до двух предприятий. Даты выпуска не назначались.

## Быстрый запуск

```sh
dotnet restore Delsk.sln --locked-mode
dotnet build Delsk.sln -c Release --no-restore
dotnet test tests/Simulation.Tests/Simulation.Tests.csproj -c Release --no-build
```

Окно: открыть `src/Client.Godot/project.godot` в Godot .NET 4.7.2.
Лаборатория: `./ResearchLab.sh`.

## Документы

`README.md`, `AGENTS.md`, `docs/SPECIFICATION.md`, `docs/ARCHITECTURE.md`, `docs/GAME_DESIGN.md`, `docs/DECISIONS.md`, `docs/ROADMAP.md`, `docs/DEVELOPMENT_GUIDE.md`, `docs/TESTING.md`, `docs/PROJECT_HISTORY.md`, `docs/DEVELOPMENT_LOG.md`, `docs/KNOWLEDGE_STATUS.md`.

## Стартовый промпт

Скопируйте новому агенту:

```text
Ты работаешь в репозитории Delsk (Шелестов Максим Евгеньевич / SKRAY).
Другого контекста, кроме Git, нет.

Прочитай README.md, AGENTS.md, docs/HANDOFF.md, docs/KNOWLEDGE_STATUS.md
и необработанные записи docs/DEVELOPMENT_LOG.md.
Поведение игры определяй по коду. Требования 0.5 и vNext 0.6 не подменяют код.
Не меняй экономику, сохранения и пороги CI без явной задачи.
После существенной работы допиши docs/DEVELOPMENT_LOG.md и обнови затронутые канонические документы.
Коммит от имени MaksShelest / Шелестов Максим Евгеньевич, без Co-authored-by.
Pull request не сливай сам.
```
