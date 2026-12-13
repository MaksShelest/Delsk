# Воспроизведение E4.4-A

[Выводы и границы измерений](../../PERFORMANCE_RESEARCH_E4_4.md). Запускать по очереди из корня ветки исследования с исходниками `395e38f2ae70d3ef1f383f446b578484b4d6ca62`. Python 3.12, Bash, GNU timeout, Linux /proc, .NET SDK 10.0.401. Нужен свежий каталог, под сборки, трассу и временные экспорты желательно несколько ГиБ. Не указывайте путь к личным сохранениям. Python проверяет условия через assert, без -O.

```bash
set -eu
export DOTNET_PROCESSOR_COUNT=2
export DOTNET_ROOT="$(dirname "$(readlink -f "$(command -v dotnet)")")"
export E44_DIR="$(mktemp -d)"
export E44_INPUT="$E44_DIR/inputs"
export PATH="$E44_DIR/tools:$PATH"
p=docs/research/e4-4
dotnet restore Delsk.sln --locked-mode --disable-parallel -m:1
dotnet build src/Research.Runner -c Release --no-restore --disable-build-servers -m:1
dotnet tool install dotnet-trace --tool-path "$E44_DIR/tools" --version 9.0.661903
```

Если доступны точки E4.3, скопируйте их в отдельный каталог E44_INPUT с именами t1000.json, t9000.json, t19000.json и соответствующими суффиксами .economy-tN.json. Если нет ни одной точки, **вместо** продолжения ниже выполните один `timeout 1800 python "$p/inputs.py"`. Он запрашивает обычный запуск Lab и сохраняет все четыре входа. Скрипт подготовки с нуля приведён для повторения на чистой машине. В исследовании повторного полного запуска не было.

Команда для единственной недостающей t15000 при наличии t9000, как в исследовании, с исходной сборкой Runner в отдельном каталоге.

```bash
dotnet build src/Research.Runner -c Release --no-restore --disable-build-servers -m:1 -o "$E44_DIR/stock"
python scripts/run_check.py --name prepare15 --timeout 1120 --log-directory "$E44_DIR/logs" -- \
  dotnet "$E44_DIR/stock/Research.Runner.dll" --script baseline --mode headless \
  --load "$E44_INPUT/t9000.json" --recovery-seed 42 --output "$E44_DIR/prepare15" \
  --ticks 15001 --compress-controller-turns true --progress true \
  --checkpoint "$E44_INPUT/t15000.json" --checkpoint-interval 1000 \
  --inspection-checkpoints true --economy-sample true --economy-diagnostics true \
  --research-human ballot-only --research-ballot self --research-continue-after-victory true
```

Далее только короткие окна. build.py копирует исходники во временный каталог, проверяет точки замены и собирает Release. В вариантах меняется только DLL Core. Базовый хост имеет дополнительные метки на границах. Время подготовки временной копии, расчёт SHA файлов и удаление временной директории не включены в длительность процесса. run.py оставляет агрегаты и SHA вне дерева исходников. При переносе рабочего пути или изменении компилятора SHA сборки может отличаться.

```bash
python -B "$p/build.py" base
for t in 1000 15000 19000; do python "$p/run.py" base "$t" "b$t"; done
python -B "$p/build.py" diag
for t in 19000 1000 15000; do python "$p/run.py" diag "$t" "d$t" profile; done
python "$p/run.py" base 19000 trace trace
bash "$p/trace.sh"
for v in kits events ledger; do python -B "$p/build.py" "$v"; done
for v in kits events ledger; do python "$p/run.py" "$v" 19000 "${v}19"; done
python "$p/run.py" base 19000 b19r
for v in events kits ledger; do python "$p/run.py" "$v" 1000 "${v}1"; done
for v in ledger events kits; do python "$p/run.py" "$v" 15000 "${v}15"; done
python "$p/run.py" kits 19000 kits19r
python "$p/run.py" events 19000 events19r
bash "$p/cost.sh" base kits events ledger
bash "$p/check.sh" base kits events ledger
python "$p/run.py" base 1000 solo single600
python "$p/run.py" base 1000 pair pair
python "$p/run.py" ledger 19000 ledger19r
for v in base ledger kits events base events kits ledger; do
  label="${v}1r"
  if test -e "$E44_DIR/$label.json"; then label="${v}1s"; fi
  python "$p/run.py" "$v" 1000 "$label"
done
bash "$p/unit.sh"
for v in base events kits ledger; do
 cp "$E44_DIR/$v/Simulation.Core.dll" "$E44_DIR/probe/"
 DOTNET_TieredCompilation=0 timeout 120 dotnet "$E44_DIR/probe/Simulation.Tests.dll" "$E44_INPUT/t19000.json" "$E44_DIR/fixed-$v.json"
done
python "$p/reduce.py" b1000 b15000 b19000 d19000 d1000 d15000 trace \
  kits19 events19 ledger19 b19r events1 kits1 ledger1 ledger15 events15 kits15 kits19r events19r solo pair ledger19r base1r ledger1r kits1r events1r base1s events1s kits1s ledger1s
```

- [windows.json](windows.json) содержит хеши DLL и входов, среду, общие для сравниваемых вариантов SHA-256 по каждому окну и измерения. reduce.py прерывает обработку при расхождении. Из сравнения байтов исключены файлы с часами, путями и профилем. Сравнение решений включает SHA несжатого потока из decisions-storage и хеш файла gzip.
- В measurements время в миллисекундах, кроме wallSeconds, объёмы в байтах. warm и steady суммарные. Из каждого значения phases или details можно получить вклад на тик делением на ticks. Тройка содержит число вызовов, суммарные мс и выделенные байты. visits — суммы за измеряемый интервал. Нулевые счётчики необязательны. heap и rss — начало и конец steady, peak — пик процесса к концу экспорта, peakRssSum — максимум суммы RSS процессов при опросе с интервалом 50 мс. Фазы могут перекрываться.
- [samples.json](samples.json) хранит верхние строки по выборкам стеков, типам объектов и событиям. Интервал задан UTC из меток хоста. В TraceLog считаются уникальные верхнеуровневые имена методов один раз на стек. Метрики gc-verbose относятся к выборочным событиям, точные счётчики процесса собраны отдельно.
- cost.sh запускает изолированное измерение на t19000. Время в микросекундах за вызов, пять групп после восьми прогревов, rebuild включает сброс и заполнение, refresh — проверку актуального курсора. Для существующего индекса событий Clear сохраняет ёмкость словарей. delta после полных GC оценивает разность удерживаемой памяти без уже выделенной ёмкости. Изменять индекс через reflection допустимо только в этом внешнем эксперименте.
- check.sh использует отдельную тестовую сборку с доступом друга Simulation.Tests, не изменяя проект тестов. После каждого запуска проверяется совпадение вывода с базой. Производственные пути чтения и записи сохранений не меняются.
