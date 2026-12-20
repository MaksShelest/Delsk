# Как повторить E6.1

Запуск из корня репозитория, Bash, Python 3.11+ и SDK .NET 10.0.401. На стенде Linux x64, AMD EPYC 9V74, 4 доступных логических процессора, 16 ГиБ, .NET 10.0.12. У Runner два логических процессора в настройке .NET. Тяжёлые локальные измерения идут последовательно. Живых моделей нет. Для каждой попытки нужен новый каталог. Цены, баланс, политика и seed одинаковы в паре.

## Два коротких запуска и один длинный

Базовая ревизия [3bd967a](https://github.com/MaksShelest/Delsk/commit/3bd967a61f5c1ec3d7ac53d4f06df2e743171f01), изменения Runner для замера [88daca8](https://github.com/MaksShelest/Delsk/commit/88daca82bacc4d878dc85f71650f9e8b9b248665). Позднейшие правки диагностики отказов, чтения прежних накопителей и Python не применялись задним числом к измеренной симуляции. Версия 1.8 из встроенного каталога, 5 участников вместе с персонажем игрока, Medium, интервал решений 5, резерв 60. Проверяются manifest.json, resolved-settings.json и configHash. Хеш бинарного происхождения в CLI не подписан.

```bash
export DOTNET_PROCESSOR_COUNT=2
root=$(mktemp -d)
runner=src/Research.Runner/bin/Release/net10.0/Research.Runner.dll
dotnet restore Delsk.sln --locked-mode --disable-parallel -m:1
timeout 180 dotnet build Delsk.sln -c Release --no-restore --disable-build-servers -m:1
dotnet "$runner" --export-i6c8-profiles config/vnext/economy.i4-mobile-equipment.json "$root/profiles"
cp config/vnext/balance.b1.json "$root/profiles/"
echo '{"npcCount":4,"difficulty":"Medium","seed":42}' > "$root/game.json"
run_world() {
  dir="$root/$1"
  mkdir "$dir"
  timeout --kill-after=30s "$3" dotnet "$runner" --script baseline \
    --scenario scenarios/vnext/long-tract-v3.json --economy "$root/profiles/real-v1-8.json" \
    --new-game "$root/game.json" --research-human algorithmic --research-continue-after-victory true \
    --research-ballot self --ticks "$2" --output "$dir/run" --compress-controller-turns true \
    --progress true --host-profile true --economy-diagnostics true --economy-sample true \
    --inspection-checkpoints true --checkpoint "$dir/recovery.json" --checkpoint-on-cancel true \
    --checkpoint-interval 1000
}
```

В отдельном чистом дереве master выполнить `run_world base 6000 900`. С тем же каталогом root в дереве E6.1 повторить сборку, выполнить `run_world after 6000 900`, сравнить через `python3 scripts/e61_results.py "$root" "$root/results"`. Затем один раз `run_world long 50000 10800`. Интервал восстановления исключает финальный тик. Для проверки частных состояний скопировать recovery.json за t19000, t20000 и t34000 при появлении соответствующей строки recovery-times.jsonl и до следующей ротации. Конечный файл будет в run/world-checkpoints. Лабораторный таймер отключён, внешняя команда ограничивает процесс. Профиль хоста добавляет измерения при сохранении обычной записи Normal. Режим профилирования с сокращённой историей не включён.

## Контроль длительного результата

```bash
timeout 1200 dotnet "$runner" --load "$root/long/recovery.json" --ticks 50000 \
  --output "$root/resume" --compress-controller-turns true --research-human algorithmic \
  --research-continue-after-victory true --research-ballot self \
  --economy-diagnostics true --economy-sample true --progress true
python3 scripts/verify_results.py "$root/long/run"
python3 scripts/e61_package.py "$root/long/run" "$root/long.zip" --checkpoint-interval 1000
python3 scripts/e61_results.py "$root" "$root/results" --long --zip "$root/long.zip" --resume "$root/resume"
```

Для сравнения с прежним архивом можно дать последней команде e61_results.py дополнительный параметр `--owner путь-к-zip`. Строки сравниваются по тикам и участникам. Файлы результатов и их история не перезаписываются. ZIP каждого экспорта имеет собственные время и идентификатор. Побайтовое равенство относится к перечисленным в comparison.json журналам, а не к техническим метаданным ZIP.

## Изолированные проверки

* `dotnet run -c Release --project tools/E6Architecture/RouteProbe -- "$root/route" --assert-fixed` проверяет AR-01. На master без последнего ключа получается InvalidRoute. Подготовленный мир, купленная машина, партия wire и несколько границ сохранения.
* Для сравнения сериализации в двух чистых каталогах использовать один и тот же `tools/E61Probe` из этой ветки с исходным кодом master и с E6.1. После сборки в Release запустить DLL без аргументов для синтетического журнала и с `large` для большого мира. На master ожидается код 2. Проба `extract файл-сохранения новый-файл-мира` в E6.1 даёт несжатый мир для пробы `world файл-мира` на обеих ревизиях. Пробы не продвигают время.
* Для контрольных M1 и M2 использовать `timeout 900 python3 scripts/e6a/worlds.py "$root" M1 M2 --jobs 1`. Это 6 участников, 7000 тиков с seed 42 на каждой из версий 1.7 и 1.8. Проверить каждую папку run командами verify_results.py, e61_package.py и функцией audit из e61_results.py с путями к run и ZIP. Для серии K выполнить `timeout 240 python3 scripts/e6a/continuity.py "$root"` после M2. В серии сравниваются один и два одновременных мира, диагностика, сохранение, продолжение и повтор команд.
* Локальные проверки инструментов — `python3 -m unittest discover -s tests/Checks -v` и `python3 -m unittest discover -s tests/Research.Lab -v` через run_check.py с лимитами 30 и 60 секунд. Применяется [штатный набор CI](../../../.github/workflows/core.yml).


## Как сравнить поздние миры

Скопировать только исходники tools/E61Probe в отдельное дерево master и собрать обе версии. Назначить old и new полные пути соответствующих DLL. Рабочий каталог при запуске содержит scenarios. Для извлечения использовать E6.1. Чтение старым Core проверяется после извлечения. На момент сравнения должны быть сохранены четыре снимка, включая конечный инспекционный.

```bash
for t in 19000 20000 34000 50000
do
  file="$root/t$t.save"
  if [ "$t" = 50000 ]; then file="$root/long/run/world-checkpoints/t50000.checkpoint.json"; fi
  timeout 240 dotnet "$new" extract "$file" "$root/t$t.world" >> "$root/sizes.jsonl"
  timeout 240 dotnet "$old" world "$root/t$t.world" >> "$root/original.jsonl"
  timeout 240 dotnet "$new" world "$root/t$t.world" >> "$root/current.jsonl"
done
python3 scripts/e61_results.py "$root" "$root/results" --long --zip "$root/long.zip" --resume "$root/resume" --probes
timeout 180 dotnet "$old" isolate "$root/t34000.world" || test "$?" -eq 2
timeout 180 dotnet "$new" isolate "$root/t34000.world"
```

Контроль старой версии повторяет команду продолжения с base/recovery.json, пределом 6000 и отдельным выходным каталогом. Проверка отказа использует те же параметры обычного мира с целью 52 и путём checkpoint под существующим обычным файлом. Для периодической записи задан `--checkpoint-interval 11`, для разовой `--checkpoint-at 11`. В обоих случаях не нужны inspection и checkpoint-on-cancel. Полученные каталоги подходят для e61_package.py.
