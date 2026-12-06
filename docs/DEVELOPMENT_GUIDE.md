# Руководство разработчика

Команды соответствуют файлам репозитория на срезе `6b924d731616b1f817048ca460d2c9ea1b60119c`.
`docs/LOCAL_SETUP.md` сохраняет полезные сценарии runner, но предлагает устаревшую ветку. Клонировать нужно `master` или ветку задачи.

## Что установить

| Инструмент | Зачем | Как закреплено |
| --- | --- | --- |
| Git | исходники | `https://github.com/MaksShelest/Delsk` |
| .NET SDK 10.0.401 x64 | сборка и тесты | `global.json`, `rollForward` отключён |
| Godot .NET 4.7.2 | окно игры и экспорт | `src/Client.Godot/project.godot`, загрузка в `.github/workflows/platform.yml` |
| Python 3.10+ | лаборатория и скрипты проверок | CI ставит 3.12. Экономику Python не считает |

Шаблоны экспорта Godot нужны для EXE и APK. Для запуска сцены из редактора они не обязательны.
SDK и Godot в среду актуализации документации не устанавливались.

Секреты репозиторий не хранит. Для подписи Android владелец даёт keystore отдельно. Файлы `*.keystore` и `*.jks` в `.gitignore`. Ключ коммерческой модели в проекте не требуется: локальный адаптер ходит на loopback Ollama, если его явно включили.

## Получить исходники

```sh
git clone https://github.com/MaksShelest/Delsk.git
cd Delsk
git switch master
```

Свои незакоммиченные изменения не удалять через `reset` или `clean`.

Проверка SDK:

```sh
dotnet --version
```

Ожидается `10.0.401`. Если выведена другая версия, поставить закреплённую рядом с уже существующими, не переустанавливая чужие SDK без нужды.

## Собрать ядро

Из корня:

```sh
dotnet restore Delsk.sln --locked-mode
dotnet build Delsk.sln -c Release --no-restore
dotnet test tests/Simulation.Tests/Simulation.Tests.csproj -c Release --no-build
```

`Delsk.sln` собирает Core, Hosting, алгоритмы, локальную модель, runner и тесты.
Решение клиента отдельное: `src/Client.Godot/Delsk.Client.sln`.

В PowerShell ограничение параллелизма передаётся как `'-m:1'`. В CI для части шагов задано `DOTNET_PROCESSOR_COUNT=1` на экспорте и `2` на тестах Linux. Это свойства среды, не игровые параметры.

Предупреждения считаются ошибками (`TreatWarningsAsErrors`). Переполнения проверяются.

## Запустить симуляцию без окна

```sh
dotnet run --project src/Research.Runner -c Release -- --script baseline --economy config/economy.json --seed 42 --ticks 120 --human-ballot self --output artifacts/run-42
```

Эта команда гоняет исторический профиль `presentation-economy-v6`. Новая Малая долина и Лесной край в клиенте собираются фабрикой `VNextI6C8DBalanceProfile.ForOrdinaryMap` от встроенного `Play.i4-mobile-equipment.json` (`src/Client.Godot/Playfield.Economy.cs`). Воспроизведение текущего профиля в опытах — `docs/IMPLEMENTATION_REPORT_LAB_ECONOMY_HIRING.md` и `docs/RESEARCH_LAB.md`.

Каталог `artifacts/` игнорируется Git. В выход попадают JSON, JSONL и CSV. `final-state.json` нельзя загружать как сохранение.

Флаг `--ticks` у свежего прогона разрешён для скриптов `baseline`, `autonomous`, `hybrid` и `model-safety`. Для остальных свежих скриптов runner требует загрузку, replay или checkpoint. При `pauseForBallots` headless ждёт `--human-ballot self`, иначе завершается с ошибкой. Это проверка `src/Research.Runner/Program.cs`.

Продолжение из checkpoint и повтор ленты описаны в `docs/HEADLESS_TESTING.md`. Имена сценариев там исторические: перед длинным прогоном проверить, что файл `scenarios/` существует.

Обычная игровая экономика для опытов лаборатории строится фабрикой `VNextI6C8DBalanceProfile.ForOrdinaryMap`, а не произвольной подменой цен в UI.

Демонстрация переговоров:

```sh
dotnet run --project src/Research.Runner -c Release -- \
  --scenario scenarios/negotiation-demo.json \
  --controllers scenarios/negotiation-demo-controllers.json \
  --script baseline --ticks 105 --output artifacts/negotiation-demo
python3 scripts/verify_negotiation_demo.py artifacts/negotiation-demo
```

Полный оконный вариант и гибрид с Ollama — в `docs/IMPLEMENTATION_REPORT_NEGOTIATION_DEMO.md`.

## Запустить игру

```sh
dotnet restore src/Client.Godot/Delsk.Client.csproj --locked-mode
dotnet build src/Client.Godot/Delsk.Client.csproj -c Debug --no-restore
```

В Godot .NET импортировать `src/Client.Godot/project.godot` и нажать Play.
Обычная сцена — `Playfield.tscn`. Окно по умолчанию 1100×720, ориентация ландшафтная, растягивание `canvas_items` / `expand`.

Экспорт с включённой галочкой Export With Debug собирает `ExportDebug` и включает символы разработчика. Без галочки — Release без режима бога. Подробности — `docs/DEVELOPER_TOOLS.md`. Правило сборки — `Directory.Build.props`.

## Лаборатория

```sh
./ResearchLab.sh
```

На Windows — двойной щелчок `ResearchLab.cmd` или `py -3`. Скрипт вызывает `scripts/research_lab.py --prepare --open-browser --port 0`.
Нужны Python и SDK. Godot и LLM не нужны. Повторный запуск открывает уже живую очередь на loopback, если процесс здоров.
Инструкция — `docs/RESEARCH_LAB.md`.

## Как менять игру

1. Правило мира — в `src/Simulation.Core`. Клиент не дублирует экономику.
2. Новый баланс обычной партии — новый профиль поверх цепочки в `src/Simulation.Hosting/VNext*Profile.cs`, с проверкой происхождения в `EconomyProfile.cs`. Старый профиль не переписывать.
3. Карта обычного старта — снимок, который выбирает `PlayMaps.NewGameResource`. Черновик редактора сам по себе в партию не попадает.
4. Команда игрока и NPC — существующий `ActionKind` и валидатор. Отдельный обход для интерфейса не добавлять.
5. Наблюдение NPC — только собственная и публичная проекция.
6. Сохранение — расширять DTO checkpoint и явно отклонять неизвестную схему. Тихую миграцию не писать.
7. После содержательной правки — запись `docs/DEVELOPMENT_LOG.md` по правилам `AGENTS.md`.

Каталог товаров и полный баланс vNext проверяются без запуска мира:

```sh
python3 scripts/extract_vnext_catalog.py --check
python3 scripts/extract_vnext_balance.py --check
```

Исходные таблицы — `docs/vnext/data/`. Игровой профиль обычной партии — не эти файлы напрямую, а резолв Hosting.

## Ресурсы

- Шрифт планшетов: Nunito в `src/Client.Godot/delsk_sawmill_ui/assets/fonts/`. Лицензия OFL хранится рядом с поставкой, см. отчёты планшетов.
- Иконки и карточки: `src/Client.Godot/tablets_v1/`, `game_ui/`.
- Модели персонажей Classic и Cozy: клиентские сцены, отчёт `docs/IMPLEMENTATION_REPORT_I6C74.md` и I9.
- Процедурный звук и лицензии — отчёт пакета 7. Не заменять лицензионные файлы выдержкой.

## Платформенные сборки

Workflow `.github/workflows/platform.yml` качает Godot 4.7.2 mono и гоняет пробы. Локальный экспорт повторять теми же версиями SDK и редактора.
Android в требованиях остаётся экспериментальным для C# Godot. Успешный APK в CI не заменяет телефон.
Windows EXE из Actions не заменяет запуск на машине владельца.

Подпись Android, учётные записи магазинов и ключи не коммитить.
