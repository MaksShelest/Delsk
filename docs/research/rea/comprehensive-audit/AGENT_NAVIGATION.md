# Навигация по коду для следующего агента

Версия, на которой это проверено: `5f2363c6fe9c86b0767ff0fd635f4b035ca5490a`. Канонические документы остаются в `docs/`. Этот файл только указывает входы, которые пришлось искать по коду.

## Правила мира

- Тик и фазы: `src/Simulation.Core/SimulationEngine.cs`, метод `Step`. Фазы 0–9: движение и зарплата, затем службы, добыча и работа, труд, рынок и спрос, истечения, выборы, проверка инвариантов.
- Касса: `Economy.cs` и вызовы проводок. Сверка для науки — `scripts/full_economy_metrics.py`, не второй калькулятор.
- Капитал: `PublicEconomy.CapitalOf` и сумма города в `PublicEconomy`.
- Труд и ничья остатка: `Labor.cs`, `LaborAllocation.Weighted`.
- Опыт и пороги: `DevelopmentContracts.cs`, `Threshold` и `ExpansionThreshold`.
- Выборы и строгое большинство: `Elections.cs`, `CompleteElection`.
- Переговоры, видимость: `Negotiations.cs`, `ObserveNegotiations`.
- Провинция: `ProvincialSupport.cs`, `NextOf`.
- Обычный профиль: цепочка `VNext*Profile.cs`, вершина `VNextI6C8DBalanceProfile`. Лабораторные рычаги — `VNextLabEconomyProfile`.
- Старт партии: `OrdinaryNewGame.cs`. Горизонт игры 1 000 000 тиков. Исследование подставляет свой.

## Политика NPC

- Сборка решения: `AlgorithmicController`.
- Фильтр Easy: `PolicyProfile.SimpleGoal`.
- Прогноз Hard: `StrategicPlanning.StrategicCandidates`.
- Баллы стройки и продажи провинции: `DevelopmentGoals.cs`.
- Зарплата и показатель степени: `HiringEconomics.ExpectedStaff`.
- Переговоры NPC: `NegotiationGoals.cs`. Флаг `NegotiationsEnabled == false` выключает. `null` оставляет включённым.
- Обычные числа контроллера приходят из `economy.npc` через `WithEconomy`.

## Наблюдение и модель

- Allowlist: `ControllerContracts.cs`, `ObserveController`.
- Планы для модели: `ModelChoices.cs`.
- Промпт: `ModelPrompt.cs`, версия `plan-choice-v1`.
- Вызов и очередь: `ModelRuntime.cs`, `OllamaAdapter.cs`.
- Пауза в клиенте: `Playfield.Models.cs`.
- Сборка runner: `ModelServices.cs`. Разные endpoint — поле `Bindings`.
- Ожидание в headless: `Program.cs`, `--model-wait`.

## Метрики

- Экспорт: `Simulation.Hosting/RunArtifacts.cs`.
- Срезы: `Research.Runner/EconomySamples.cs`.
- Хеш каждый тик: `GameSession.cs`, `MeasuredStateHash`.
- Формулы: `scripts/research_metrics.py`, `scripts/full_economy_metrics.py`.
- Стьюдент: `scripts/research_statistics.py`. Знаковый критерий живёт отдельно в `scripts/analyze_economy_h1.py`.
- Текст вывода: `scripts/research_findings.py`.
- Найм: `Research.Runner/HiddenHiringStudy.cs`, `HiringAgent.cs`.

## Проверки при правке

| Подсистема | Что прогнать |
| --- | --- |
| Оценщик найма | `--hidden-hiring` seeds 17 и 18, плюс тест на ничью и на неверный k |
| Текст отчёта | `tests/Research.Lab` |
| Хеш тика | финальный hash seed 17 на 300 и на 2000 тиках до и после |
| Гибрид | обычный план по-прежнему отвергает hybrid. Новый план требует model-wait. Фикстура отказа не становится нулём |
| Профиль экономики | не менять `vnext-i6c8d-economic-balance-1`. Лабораторный профиль сравнивать с контролем |
| Checkpoint | не поднимать 64 и 512 МиБ. Не менять чтение старых схем |

## Воспроизведение, которое уже лежит в репозитории

- Этот аудит: `docs/research/rea/comprehensive-audit/REPRODUCTION.md` и `evidence/`.
- Предыдущий научный аудит: `docs/research/rea/rea-01/`.
- Команды лаборатории описаны в `docs/RESEARCH_LAB.md`. Часть файла историческая. Рабочая форма города — пресеты `research_lab_presets.py`.

## Частые ошибки следующего агента

- Чинить баланс, чтобы уровень II наступил в коротком прогоне.
- Называть капитал прибылью.
- Считать Hard победителем по финалу t10000.
- Включать гибрид в обычную форму города.
- Подменять недоступную модель удачным JSON.
- Повышать порог CI.
- Писать миграцию сохранений.
- Удалять `WageExponent` из обычного наблюдения.
- Считать каждый тик независимым наблюдением.
- Копировать третий вариант знакового критерия вместо одного общего.
