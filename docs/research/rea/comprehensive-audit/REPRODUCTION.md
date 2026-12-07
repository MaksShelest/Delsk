# Воспроизведение

## Среда этого аудита

- Дата прогонов: 7 декабря 2026, Europe/Samara, примерно 01:35–02:10.
- Код: `5f2363c6fe9c86b0767ff0fd635f4b035ca5490a`.
- ОС прогона: Linux. Это не Windows 11 владельца и не его видеокарты.
- Python 3.12.3.
- .NET SDK 10.0.401, поставлен локально в домашнем каталоге среды. `global.json` требует именно эту версию, `rollForward` выключен.
- В манифесте прогона `runtimeVersion` был `10.0.12`.
- Godot не запускался.
- `curl` к `http://127.0.0.1:11434/api/tags` завершился отказом соединения.

Сборка:

```sh
export PATH="$HOME/.dotnet:$PATH" DOTNET_ROOT="$HOME/.dotnet"
dotnet restore src/Research.Runner/Research.Runner.csproj --locked-mode
dotnet build src/Research.Runner/Research.Runner.csproj -c Release --no-restore
```

Фактический результат: сборка успешна, 0 предупреждений, около 13 с после restore.

Тесты лаборатории:

```sh
python3 -m unittest discover -s tests/Research.Lab -v
```

Фактический результат: 94 теста, код 0, 5,2 с. Полный xUnit не запускался.

## Общий вид городского прогона

Планы лежали во временном каталоге и вызывали `scripts/research_lab.py --run` без браузера. Существенные поля:

- сценарий `scenarios/vnext/compact-valley-i6c8c.json` или `scenarios/vnext/woodland-region-i6c8c.json`;
- экономика `ordinary-current`, `ordinary-demand`, `ordinary-development`, `ordinary-combined`;
- `ordinaryNpcCount` 3, если не сказано иное;
- `startingIndustry` `woodworking`;
- `electionPolicy`: человек `ballot-only`, бюллетень `self`, продолжение после победы включено;
- режим `algorithmic`.

Тик равен одной активной секунде (`tickSeconds: 1` в манифесте). 3600 тиков — один час. 10000 тиков — 2 часа 46 минут 40 секунд.

Повтор детерминизма, seed 17, 300 тиков, тот же профиль. Второй хеш:

`1209f81a879e4c59c97745d72bdc00c2581cf3024001f44e13b299e8a4c41b38`

Он совпал с первым прогоном. Код выхода 0. Время второго прогона около 3,9 с.

## Найм

Профиль, который экспортирует runner из `config/vnext/economy.i4-mobile-equipment.json` командой `--export-i6c8-profiles`, файл `i6c8d.json`. Карта `scenarios/vnext/compact-valley-i6c8c.json`.

```sh
dotnet src/Research.Runner/bin/Release/net10.0/Research.Runner.dll \
  --hidden-hiring /tmp/rea-profiles/i6c8d.json \
  scenarios/vnext/compact-valley-i6c8c.json verify 18 1 /tmp/rea-hiring-18
dotnet src/Research.Runner/bin/Release/net10.0/Research.Runner.dll \
  --hidden-hiring /tmp/rea-profiles/i6c8d.json \
  scenarios/vnext/compact-valley-i6c8c.json discovery 18 2 /tmp/rea-hiring-disc18
```

Оба кода выхода 0, около 7 и 8 секунд. Каталог вывода должен быть пуст до старта. Сводка скопирована в `evidence/hiring_seed18.json`.

## Профиль времени

```sh
dotnet src/Research.Runner/bin/Release/net10.0/Research.Runner.dll \
  --scenario <сценарий долины> --economy <профиль i6c8d> \
  --new-game <json npcCount=3 difficulty=Medium startingIndustry=woodworking seed=17> \
  --script baseline --mode headless --ticks 2000 \
  --research-human ballot-only --research-ballot self \
  --research-continue-after-victory true \
  --host-profile true --output <пустой каталог>
```

Фактический результат: код 0, 15,3 с симуляции, среднее 7,63 мс/тик. Фазы — `evidence/host_profile_2000.json`.

Шесть NPC, 600 тиков, тот же флаг профиля: код 0, 8,2 с, среднее 13,67 мс/тик, население 145.

Десять NPC, 600 тиков: код 0, 9,7 с, среднее 16,1 мс/тик, население 225. На этом коротком горизонте дороже всех политика NPC, 2,6 с, затем хеш, 1,8 с.

Переговоры выключены, seed 18, 3600 тиков, тот же обычный профиль, в контроллерах `negotiationsEnabled: false`. Код 0, 29,8 с. Длина `negotiations.json` равна 0. Победитель тика 1800 — участник 3. Ветка по умолчанию того же seed: 20 событий, победитель участник 2.

Профиль «Развитие», seed 17, 10 000 тиков. Код 0, 333 с, среднее 33,3 мс/тик. Выпуск 440, как у контроля. Опыт молока 460. Уровень зданий I. Целей расширения в журнале нет.

## Конфликт критериев

```sh
python3 - << 'PY'
import math, sys
sys.path.insert(0, 'scripts')
from research_statistics import student_t_two_sided_p
diffs = [-475.51, -462.28]
n = 2
mean = sum(diffs) / n
sd = (sum((d - mean) ** 2 for d in diffs) / (n - 1)) ** 0.5
t = mean / (sd / n ** 0.5)
pos = sum(d > 0 for d in diffs)
sign = min(1, 2 * sum(math.comb(n, k) for k in range(min(pos, n - pos) + 1)) / 2 ** n)
print(student_t_two_sided_p(t, n - 1), sign)
PY
```

Фактический результат этой сессии: p Стьюдента 0,0089806, знаковый p 0,5. Сохранено в `evidence/stat_conflict.json`.

## Чего в списке нет

Команды PowerShell для компьютера владельца записаны в `FIRST_REAL_LLM_EXPERIMENT.md` и здесь не повторяются как выполненные.
