# REA-02–08. Сводный аудит Delsk

Исследовательский разбор без изменения правил игры. Основание — `5f2363c6fe9c86b0767ff0fd635f4b035ca5490a` (`master` после PR #117 и #118). Автор проекта — Шелестов Максим Евгеньевич / SKRAY.

Это не реализация новых функций и не исправление найденных дефектов. Игровые исходники, профили, тесты и CI не менялись.

## С чего читать

| Документ | Для кого |
| --- | --- |
| [EXECUTIVE_SUMMARY.md](EXECUTIVE_SUMMARY.md) | Главные выводы |
| [SCIENCE_READY.md](SCIENCE_READY.md) | Что уже можно исследовать и что блокирует диссертацию |
| [FIRST_REAL_LLM_EXPERIMENT.md](FIRST_REAL_LLM_EXPERIMENT.md) | Как впервые запустить настоящую модель |
| [IMPLEMENTATION_ROADMAP.md](IMPLEMENTATION_ROADMAP.md) | Порядок будущих правок |
| [FINDINGS.json](FINDINGS.json) | Реестр находок |
| [REPRODUCTION.md](REPRODUCTION.md) | Команды и среда |
| [AGENT_NAVIGATION.md](AGENT_NAVIGATION.md) | Куда смотреть в коде |
| [NEXT_TASKS/](NEXT_TASKS/) | Промпты для следующих агентов |

## Направления

| Каталог | Вопрос |
| --- | --- |
| [rea-02-laboratory](rea-02-laboratory/REPORT.md) | Лаборатория и метрики |
| [rea-03-llm](rea-03-llm/LLM_ARCHITECTURE_AUDIT.md) | Языковые агенты |
| [rea-04-economy](rea-04-economy/ECONOMY_AUDIT.md) | Экономика и уровни предприятий |
| [rea-05-npc](rea-05-npc/NPC_BEHAVIOR_AUDIT.md) | Алгоритмические NPC |
| [rea-06-reliability](rea-06-reliability/BUG_CATALOG.md) | Надёжность |
| [rea-07-performance](rea-07-performance/PERFORMANCE_AUDIT.md) | Скорость и масштаб |

Компактные числа прогонов — в [evidence/](evidence/). Полные журналы миров в Git не входят: они остались в `artifacts/rea-comprehensive/` и во временных каталогах прогона.

REA-01 лежит в `docs/research/rea/rea-01/` и остаётся свидетельством своего прогона. Этот аудит его не переписывает. Где вывод повторен измерением, это сказано в реестре. Где REA-01 не хватало карты, вывод новый.
