# REA-01. Воспроизведение

Основание: `92b6f6d4287190a3ee58b26d730976392f9f6509` на `master` после `git fetch origin master` 6 декабря 2026, 23:38 Europe/Samara. `origin/master` совпал с этим SHA. `git merge-base --is-ancestor 92b6f6d HEAD` завершился кодом 0. Рабочее дерево до ветки аудита было чистым.

Команды ниже запускать из корня репозитория. Каталог `/tmp/rea01-pilot` — сырой вывод этой сессии. В Git он не входит. Сводка, по которой написан отчёт, — `docs/research/rea/rea-01/pilot_results.json`.

## Что было установлено только в сессии

.NET SDK `10.0.401` из `global.json` в этой среде сначала отсутствовал. Установщик положил его в `/tmp/dotnet`. Это не зависимость репозитория и не изменение машины владельца.

```sh
curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
bash /tmp/dotnet-install.sh --version 10.0.401 --install-dir /tmp/dotnet
export PATH="/tmp/dotnet:$PATH"
export DOTNET_ROOT=/tmp/dotnet
export DOTNET_CLI_HOME=/tmp/dotnet-home
export DOTNET_CLI_TELEMETRY_OPTOUT=1
dotnet --version
```

Ожидаемая строка: `10.0.401`.

На машине владельца достаточно SDK из `global.json` в обычном `PATH`. Повторная установка в `/tmp` не нужна.

## Сборка и статистические тесты

```sh
dotnet restore src/Research.Runner/Research.Runner.csproj --locked-mode
dotnet build src/Research.Runner/Research.Runner.csproj -c Release --no-restore
python3 -m unittest discover -s tests/Research.Lab -p 'test_r2.py' -v
python3 -m unittest discover -s tests/Research.Lab -p 'test_h1_statistics.py' -v
```

В этой сессии сборка Release завершилась без предупреждений за 13,87 с. `test_r2.py` — 16 тестов, код 0. `test_h1_statistics.py` — 5 тестов, код 0. Полный xUnit, Godot и полный `unittest discover` лаборатории не запускались: прежний полный discover ушёл в долгий прогон и был остановлен, поэтому он не считается ни успехом, ни отказом набора.

## Пилот скрытого найма

Профиль экспортирует сам runner. Экономические числа профиля не редактировались.

```sh
RUNNER=src/Research.Runner/bin/Release/net10.0/Research.Runner.dll
OUT=/tmp/rea01-pilot
rm -rf "$OUT"
mkdir -p "$OUT"
dotnet "$RUNNER" --export-i6c8-profiles config/vnext/economy.i4-mobile-equipment.json "$OUT/profiles"
PROFILE=$OUT/profiles/i6c8d.json
MAP=scenarios/vnext/compact-valley-i6c8c.json
```

Проверка различимости, по одному пустому каталогу на seed. В этой сессии каждый прогон занял 7–8 с.

```sh
for seed in 1 2 7 17 18 19 42 43 44 100 256 1001; do
  timeout 90 dotnet "$RUNNER" --hidden-hiring "$PROFILE" "$MAP" verify "$seed" 2 "$OUT/verify-$seed"
done
```

Открытие правила. Seed 17 повторяет опубликованный алгоритм. Seeds 18, 19 и 42 проверяют, не является ли нулевая ошибка holdout свойством одного seed.

```sh
for seed in 17 18 19 42; do
  timeout 120 dotnet "$RUNNER" --hidden-hiring "$PROFILE" "$MAP" discovery "$seed" 2 "$OUT/discovery-$seed"
done
timeout 120 dotnet "$RUNNER" --hidden-hiring "$PROFILE" "$MAP" discovery 17 2 "$OUT/discovery-17-replay" \
  --recorded "$OUT/discovery-17/hiring-journal.jsonl"
timeout 120 dotnet "$RUNNER" --hidden-hiring "$PROFILE" "$MAP" change 19 2 "$OUT/change-19"
timeout 120 dotnet "$RUNNER" --hidden-hiring "$PROFILE" "$MAP" boundaries 19 1 "$OUT/boundaries-19"
```

Повтор журнала обязан сохранить оценки. В этой сессии scores seed 17 совпали с прямым прогоном и с `docs/verification/lab-economy-hiring/discovery-summary.json`.

Живая модель не вызывалась. Проверка порта:

```sh
python3 -c 'import socket; s=socket.socket(); s.settimeout(2); s.connect(("127.0.0.1",11434))'
```

В этой сессии соединение было отклонено. Это не измерение качества модели.

## Разбор без нового прогона Core

```sh
python3 docs/research/rea/rea-01/pilot_reanalysis.py /tmp/rea01-pilot docs/research/rea/rea-01/pilot_results.json
```

Скрипт читает CSV I10, доказательство найма и, если каталог существует, сводки пилота. Он не исполняет `LaborAllocation` внутри Core: целочисленная ничья остатка пересчитана отдельно и помечена как проверка механизма.

Опубликованные таблицы, которые разбираются без нового мира:

- `docs/verification/i10/runs.csv`
- `docs/verification/i10/r2-runs.csv`
- `docs/verification/i10/r2-comparison.csv`
- `docs/verification/i10/participants.csv`
- `docs/verification/lab-economy-hiring/hiring-proof.json`
- `docs/verification/lab-economy-hiring/discovery-summary.json`

## Что этой командой не воспроизводится

- Партия на 10 000 тиков. В отчёте I10 она уже посчитана; здесь она не повторялась.
- Любой вывод о живой языковой модели.
- Полный набор xUnit и клиент Godot.
- Случайная выборка всех возможных seed. Список выше выбран в ходе аудита после опубликованных 17 и 18. Доля 6/12 — описание этого списка, не предзарегистрированная вероятность.
