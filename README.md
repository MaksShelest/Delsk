# Delsk

Одиночная экономическая игра с автономными NPC и исследовательский стенд той же симуляции.
Автор замысла и материалов — **Шелестов Максим Евгеньевич** (GitHub: `MaksShelest`).
В исходной спецификации автор указан как «Максим / SKRAY». Рабочее имя репозитория — Delsk.
Отдельное маркетинговое название не утверждалось.

Человек и NPC живут в одном мире: добывают сырьё, покупают землю, строят производства, возят товары, торгуют и участвуют в выборах. Правила считает общее ядро C#. Клиент Godot только показывает мир и отправляет те же команды.

## Состояние

Новая партия открывается на «Длинном тракте» v3, 120 × 28, с [«Реалистичной экономикой 1.8»](docs/research/e6-0/README.md). Жители покупают еду на зарплату, город оплачивает ограниченную помощь. Предприниматели продают товары через лавочки и могут назначить водителя для регулярного снабжения и сбыта. На карте есть старая дорога. Сохранённые миры продолжаются со своими правилами. Доступны прежние карты и профили.

[Результаты E5.5](docs/research/e5-5/README.md) · [Примеры в игре](docs/ux/e5-5/UX_AUDIT.md) · [Лаборатория](docs/research/e5-5/lab.md)

Программная симуляция, алгоритмические NPC, необязательная локальная модель, лаборатория опытов и оконный клиент есть в репозитории.

Физические Windows и Android, живая локальная LLM на машине владельца, устойчивое развитие до V уровня и окупаемость техники и дорог по-прежнему не закрыты как приёмка.
Релизных тегов нет.

Подробности и оговорки — в [передаче проекта](docs/HANDOFF.md) и [паспорте документации](docs/KNOWLEDGE_STATUS.md).

## Технологии

| Часть | Версия в репозитории |
| --- | --- |
| .NET SDK | 10.0.401, `rollForward: disable` (`global.json`) |
| Целевая платформа | `net10.0` (`Directory.Build.props`) |
| Godot | .NET 4.7.2, рендерер GL Compatibility (`src/Client.Godot/project.godot`) |
| Python | 3.10+ для лаборатории и проверок; экономика на Python не считается |
| Деньги | целые `minor`, 100 minor = 1 монета |

## Возможности обычной партии

- Старт с 300 монетами в актуальном профиле и 200 в классическом, выбор одной из четырёх стартовых отраслей и одноразовая помощь провинции на первый участок, корпус, материалы и сырьё.
- Промышленный участок 2×3 покупается целиком. Ничейные природные клетки можно добывать вручную до покупки.
- Производство, склады, транспорт, дороги, рынок столицы, договоры между участниками, численный найм и выборы.
- Несколько независимых сохранений: «Мои миры», «Продолжить», имя и seed новой партии.
- Алгоритмические NPC без нейросети. Локальная модель на ПК необязательна и не входит в ядро правил.
- Лаборатория опытов через `ResearchLab.sh` / `ResearchLab.cmd` и отдельная демонстрация переговоров в меню клиента.

## Быстрый запуск

Нужен .NET SDK **10.0.401 x64**. Из корня репозитория:

```sh
dotnet restore Delsk.sln --locked-mode
dotnet build Delsk.sln -c Release --no-restore
dotnet test tests/Simulation.Tests/Simulation.Tests.csproj -c Release --no-build
```

Исторический прогон ядра без окна. Это профиль `presentation-economy-v6` из `config/economy.json`, а не новая Малая долина:

```sh
dotnet run --project src/Research.Runner -c Release -- --script baseline --economy config/economy.json --seed 42 --ticks 120 --human-ballot self --output artifacts/run-42
```

Игровое окно: Godot **.NET** 4.7.2, проект `src/Client.Godot/project.godot`.
В настройках «Оформление и персонажи» можно включить [«Мультяшное 2.0»](docs/visual/cartoon-2/README.md) для всего открытого мира.
Порядок запуска [лаборатории](docs/research/e5-3/lab.md) без Godot описан для `./ResearchLab.sh` (Windows: `ResearchLab.cmd`). Нужны Python 3.10+ и тот же SDK.

Команды, карты профилей и границы проверок — в [руководстве разработчика](docs/DEVELOPMENT_GUIDE.md) и [тестировании](docs/TESTING.md).

## Документация

| Вопрос | Документ |
| --- | --- |
| С чего начать новому разработчику или агенту | [docs/HANDOFF.md](docs/HANDOFF.md) |
| Что делает продукт сейчас | [docs/SPECIFICATION.md](docs/SPECIFICATION.md) |
| Как устроен код, сохранения и сборка | [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) |
| Зачем продукт устроен так | [docs/GAME_DESIGN.md](docs/GAME_DESIGN.md), [docs/DECISIONS.md](docs/DECISIONS.md) |
| Как развивался | [docs/PROJECT_HISTORY.md](docs/PROJECT_HISTORY.md) |
| Что дальше | [docs/ROADMAP.md](docs/ROADMAP.md) |
| Как поддерживать знания | [AGENTS.md](AGENTS.md), [docs/DEVELOPMENT_LOG.md](docs/DEVELOPMENT_LOG.md), [docs/KNOWLEDGE_STATUS.md](docs/KNOWLEDGE_STATUS.md) |

Исходные требования 0.5 лежат в [docs/requirements/game_specification.md](docs/requirements/game_specification.md).
Требования vNext 0.6 — в [docs/vnext/DELSK_SPECIFICATION_VNEXT.md](docs/vnext/DELSK_SPECIFICATION_VNEXT.md).
Оба файла описывают намерения и правила. Фактическое поведение текущей сборки сверяют с кодом и с `docs/SPECIFICATION.md`.
