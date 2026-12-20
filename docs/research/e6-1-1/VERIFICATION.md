# Как проверить E6.1.1

## Условия и происхождение

База короткой пары — [master после #151](https://github.com/MaksShelest/Delsk/commit/a6d7cb7bf7ac3bcc5579e69ebab0766af2371292). Длинная точка отсчёта — сохранённые первичные данные [прогона E6.1](../e6-1/REPRODUCE.md) на этом же стенде. Повторно старые 50 тысяч тиков не запускали. Измеряемая новая версия Runner — [5812d99](https://github.com/MaksShelest/Delsk/commit/5812d996a148e4ef120565a87d282562618dc4ac). Позднейшие правки учёта выходных файлов, диагностики без профиля, лаборатории, тестов и отчётов к этому измерению задним числом не применялись. Контрольные продолжения выполнялись после этих правок.

Linux x64, AMD EPYC 9V74, лимит среды 4 CPU и 16 ГиБ, .NET SDK 10.0.401, runtime 10.0.12, Python 3.12.14. Release, DOTNET_PROCESSOR_COUNT=2 для обеих версий. Один мир, без конкурирующей тяжёлой сборки и без LLM. Технический параметр DELSK_WORKERS меняется с одного на два для перекрытия SHA-256 со следующим шагом. Это сравнение двух конфигураций на одной машине. Затраты второго потока видны по CPU. Однопоточное продолжение измеряется отдельно.

Длинный тракт v3, профиль real-economy-v1-8, seed 42, четыре NPC и алгоритмический игрок, Medium, шаг 5, резерв 60, голос за себя, продолжение после победы. Normal с профилем хоста и экономическими срезами. Отдельные t3000 и t50000. Время в таблицах считает Runner. Запуск процесса, разбор CLI, независимая проверка и упаковка ZIP не входят в elapsedSeconds. Таймеры отдельных фаз пересекаются.

## Команды

В каждом дереве выполнить сборку, экспорт профилей и подготовку game.json по [командам E6.1](../e6-1/REPRODUCE.md#два-коротких-запуска-и-один-длинный). Для результатов выбрать один новый каталог root за пределами Git. Использовать Bash в корне соответствующего дерева. Для базы выбрать workers=1 и пустой extra, для двух новых запусков workers=2 и extra=(--indexed-history true).

```bash
export DOTNET_PROCESSOR_COUNT=2 DELSK_COMMIT=$(git rev-parse HEAD)
runner=src/Research.Runner/bin/Release/net10.0/Research.Runner.dll
run_world() {
  dir="$root/$1"
  mkdir "$dir" || return 1
  DELSK_WORKERS="$workers" timeout --kill-after=30s "$3" dotnet "$runner" \
    --script baseline --scenario scenarios/vnext/long-tract-v3.json \
    --economy "$root/profiles/real-v1-8.json" --new-game "$root/game.json" \
    --research-human algorithmic --research-continue-after-victory true \
    --research-ballot self --ticks "$2" --output "$dir/run" --progress true \
    --compress-controller-turns true "${extra[@]}" --host-profile true \
    --economy-diagnostics true --economy-sample true --inspection-checkpoints true \
    --checkpoint "$dir/recovery.json" --checkpoint-on-cancel true --checkpoint-interval 1000
}
# master
workers=1
extra=()
run_world base 3000 900
# В дереве E6.1.1 после повторного определения функции и DELSK_COMMIT
workers=2
extra=(--indexed-history true)
run_world short 3000 900
timeout 10900 python3 scripts/e611_memory.py "$root/long" > "$root/resources.jsonl" &
run_world long 50000 10800
```

Для полной сверки old указывает на каталог длинного запуска E6.1 с recovery.json, файлами экономики и подкаталогом run. Большие исходные файлы в Git не входят. Публикуемые контрольные суммы позволяют проверить отдельный повтор без старого каталога. Для независимого чтения одного решения см. [форматы](STORAGE.md).

```bash
timeout 1200 python3 scripts/e611_control.py "$root" --old "$old/recovery.json"
timeout 1200 python3 scripts/e611_control.py "$root"
timeout 500 python3 scripts/e611_history.py "$root/v3" --compare "$old/run" > "$root/v3-history.json"
if ! cmp -s "$root/v3/decisions.dag.zip" "$root/v4/decisions.dag.zip"; then
  timeout 500 python3 scripts/e611_history.py "$root/v4" --compare "$old/run" > "$root/v4-history.json"
fi
timeout 500 python3 scripts/verify_results.py "$root/long/run"
timeout 360 python3 scripts/e61_package.py "$root/long/run" "$root/economy.zip" --checkpoint-interval 1000
timeout 500 python3 scripts/e611_history.py "$root/long/run" --compare "$old/run" --fields "$root/fields.csv" > "$root/history.json"
timeout 60 python3 scripts/e611_history.py "$root/short/run" --compare "$root/base/run" > "$root/history-short.json"
for d in base short long; do
  tick=3000
  actor=2
  if [ "$d" = long ]; then
    tick=49996
    actor=1
  fi
  for size in single group; do
    first=$tick
    [ "$size" != group ] || first=$((tick-100))
    timeout 90 python3 scripts/e611_history.py "$root/$d/run" --range "$actor" "$first" "$tick" > "$root/$d-$size.json"
  done
done
timeout 150 dotnet build tools/E61Probe -c Release
probe=tools/E61Probe/bin/Release/net10.0/E61Probe.dll
timeout 180 dotnet "$probe" restore "$old/run/world-checkpoints/t50000.checkpoint.json" > "$root/load-old.json"
timeout 180 dotnet "$probe" restore "$root/long/run/world-checkpoints/t50000.checkpoint.json" > "$root/load-new.json"
timeout 240 dotnet "$probe" pages "$root/synthetic" synthetic > "$root/synthetic-final.json"
# Файлы tN.world получены командой extract из четырёх состояний E6.1
for n in 19000 20000 34000 50000; do
  timeout 180 dotnet "$probe" world "$old/t$n.world" >> "$root/worlds.jsonl"
done
timeout 180 python3 scripts/e611_sections.py "$old" "$root/sections.csv"
timeout 240 python3 scripts/e611_results.py "$root" "$old/run" "$root/economy.zip" "$root/report"
```

Для memory.csv внешний наблюдатель раз в две секунды читает run-progress.json и записывает первую видимую точку каждой следующей тысячи в resources.jsonl. Счётчики anon и file относятся ко всей группе Linux. Между heartbeat и публикацией нового checkpoint есть сдвиг. Для точных границ использовать recovery-times.jsonl. При отсутствии внешнего наблюдателя файл памяти можно пропустить.

## Что проверить на Windows

1. Собрать Release .NET 10 и Godot, открыть новый и старый план в лаборатории, проверить действующий режим и лимит рабочих потоков.
2. На NTFS проверить замену при занятом файле, нехватке места, работе антивируса и принудительном завершении процесса между страницами и манифестом. Загрузить предыдущий слот, перенести комплект в каталог с кириллицей и пробелами. Открыть переносимую инспекцию в клиенте.
3. Проверить паузу, остановку и возобновление двух миров с отдельными графиками. Закрыть браузер, перезапустить лабораторию и сверить экспорт решения, архива и экономики. Повторить адресные проверки, затем одну контрольную дистанцию, сверить хеши, время, GC, доступную память и свободное место перед экспериментом t100000.

## Сохранение и восстановление

Из старого слота t49000 с одним рабочим потоком получено 56,97 с симуляции за 1000 тиков. Из нового слота с двумя потоками получено 41,91 с. С учётом запуска и завершения процессы заняли 75,84 и 59,00 с. Оба достигли хешей непрерывного мира t50000. Для каждого сопоставлены восемь файлов (метрики, труд, события, публичные события, проводки, команды, агенты, итоговое состояние) и экономическая диагностика. Сравнение загрузки одного и того же конечного мира вынесено в [раздел о сохранениях](STORAGE.md).

Непрерывный индекс занимает на 264 байта больше, чем индекс продолжения. Во всех страницах ходов совпадают метаданные и ссылки. Разница в числе позиций графа (1 081 804 против 1 079 533). Последние 2 271 позиции в непрерывном архиве пусты. Они не достижимы из наблюдений. Индексы после продолжения с конвертов 3 и 4 совпадают побайтово. Критерий для разных физических архивов — исходный поток решений.

В E611Tests проверены две сессии с поэтапной прямой сериализацией, немедленное обнаружение подмены итога голосования, перенос файлов и независимые слоты, пропавшая и повреждённая страница, размеры на входе и после распаковки, неправильная заявленная длина, контроль очистки. Отказ места эмулируется IOException после частичной записи манифеста. В этих же условиях проверяются прерывание, запрет доступа и короткая запись. Исходная и резервная точки после неудачи загружаются. Это проверка протокола публикации, реальные сбои питания и заполнение диска не моделировались.

Полный архив закрытой попытки t3000 проверен отдельно через Snapshot.package на копии структуры лаборатории. Получены 4 851 161 байт за 2,68 с, проверены CRC, отсутствие пропущенных файлов, обе версии слота, 22 страницы, инспекция и ZIP_STORED для решений. Для t50000 выпущен отдельный экономический пакет 995 944 байта, подготовка 32,02 с с одновременными контрольными задачами. У него incomplete=false, reportState=ready, 49 записей о сохранениях и 51 окно производительности включая завершающую границу. Формат и размер журнала указаны в performance-diagnostics.json. У CLI нет заверенного паспорта сборки лаборатории, поэтому поле commitVerified не устанавливается в true. Измеренная ревизия записана в исходном манифесте Runner и сводке сравнения.

## Сравнительные миры и бюджет

| Серия | Исследовательские тики | Проверка |
|---|---:|---|
| База и новая версия с нуля | 3 000 + 3 000 | Одинаковые пять участников, все тики и исходные решения |
| Основное измерение | 50 000 | Один непрерывный мир. Сопоставление с ранее выпущенной E6.1 |
| Продолжения | 1 000 + 1 000 | Старое и новое сохранения t49000 |
| M1 и M2 | 7 000 + 7 000 | Шесть участников, профили 1.7 и 1.8. Конфигурация, мир и контроллеры совпали с [контролем](../e6-1/control.json) |
| K | 800 × 5 | Одиночный запуск, два параллельных мира, Detailed и replay |
| Всего | **76 000** | Без повторного 50-тысячного прогона и без обращения к живой модели |

В паре K один процесс простоял на паузе около 0,60 с, после снятия паузы остановлен на t225. Другая попытка в отдельном каталоге со своими сохранениями и профилем достигла t800. После загрузки первого мира исполнено ещё 575 тиков. Граница остановки зависит от планирования и heartbeat. Для всех завершённых запусков с контроллерами совпали их хеши, восемь файлов и JSON всех решений. Для replay совпал хеш мира, контроллеры не вызывались. Участники 1, 3 и 4 основного мира имели по два предприятия в таблице предприятий. Дополнительные сценарии перевозок, незавершённых партий, маршрутов и поставок покрываются тестами проекта.

Отдельно проверены подготовленные состояния t19000, t20000, t34000, t50000. Для каждого восемь повторов хеша сопоставлены с прямой сериализацией и с эталоном E6.1. Количество повторно сериализованных архивных проводок равно нулю. Замеры micro сделаны при конкурентной постобработке, поэтому для оценки скорости используются интервалы одиночного запуска. Стандартные тесты, эти повторы и синтетические проверки, включая следующий шаг двух копий тестового мира, не являются исследовательскими сериями.

Независимый verify_results.py на t50000 завершился успешно. Доступны команды воспроизведения выше. В дополнение к решению и протоколу загрузки проверяются хеши конфигурации, лент, событий, движения денег, агентов и итогового мира. Сравнение распакованной сессии включает внутренние состояния PRNG, незавершённые операции, выборы, маршруты, персонал, предприятия, оборудование, запасы и контрольную память NPC. Независимый экономический расчёт опирается на e61_results.audit и повторное получение таблицы participants.csv по первичным данным.

## Итоги локальных проверок

Release Delsk.sln и E61Probe собраны без ошибок и предупреждений. После контрольных прогонов проверка очистки стала учитывать и переформатированный манифест резервной копии. Этот случай включён в тест ротации. Конечный комплект восстановления перенесён ZIP-архивом в другой каталог. Проверены CRC, загрузка основного t49000 и резервного t48000. Состав комплекта вместе с экономикой — 299 файлов, сжатый архив 27 025 210 байт.

* 322 адресных теста Simulation.Tests прошли, пропусков нет. Набор классов указан ниже. Включены тесты чтения старых сохранений, проверки форматов, восстановления маршрута и платежей.
* 203 теста Research.Lab и 52 теста Checks прошли через run_check.py со штатными лимитами 60 и 30 секунд. Финальный тест читателя включает пробелы, вложенные массивы, null, кириллицу и недопустимые границы.
* Форма лаборатории прошла проверку в Chromium 154.0.8037.57 без отдельного запуска live. Проверены синтаксис скриптов и HTTP-выгрузка. Настоящие параллельные процессы, пауза и остановка измерены отдельно серией K. На Windows и физических устройствах испытаний не было. Живые модели не вызывались.

```bash
filters=()
for name in E611Tests E61HashTests E61RouteTests E61CheckpointTests FreeTradeTests ProductionFlowTests \
    E6aMeasurementTests IndustrialMeasurementsTests H2StorageTests EconomyProfileTests NpcCheckpointG1Tests \
    CheckpointTests SavedWorldTests WorkshopD1Tests ProjectionHashR2Tests CapitalDemandTests CapitalTradeTests \
    ElectionTests DeliveryTests SupportTests StoppedElectionTests ContinuousSupplyTests; do
  filters+=(-class "Simulation.Tests.$name")
done
timeout 300 dotnet tests/Simulation.Tests/bin/Release/net10.0/Simulation.Tests.dll -noLogo -noColor -maxThreads 1 "${filters[@]}"
python3 scripts/run_check.py --name research-lab-unit --timeout 60 --log-directory "$root/checks" -- python3 -m unittest discover -s tests/Research.Lab -v
python3 scripts/run_check.py --name ci-tools-unit --timeout 30 --log-directory "$root/checks" -- python3 -m unittest discover -s tests/Checks -v
node --check scripts/research_lab.js
node --check scripts/research_lab_actor.js
timeout 360 python3 scripts/check_research_city_ui.py --output "$root/ui" --chromium "$(command -v chromium)"
```
