# DELSK E6.9.1 · промышленные предприятия и V12

[Результаты](RESULTS.md) · [Прогрессия](PROGRESSION.md) · [Расчёт рецептов](RECIPE_BALANCE.md) · [Инвестиции](INVESTMENTS.md) · [Специализация](SPECIALIZATION.md) · [Торговля](TRADE.md) · [Решения V12](V12.md) · [Скорость](PERFORMANCE.md) · [Проверки](VALIDATION.md) · [Дальнейшая работа](NEXT_ITERATION.md)

Основой послужил [PR #173](https://github.com/MaksShelest/Delsk/pull/173) на ревизии 96408264. Сохранены [E6.9](../e6-9/README.md), [E6.8.1](../e6-8-1/README.md) и результаты [первого](../e6-7-9/RESULTS.md), [второго](../e6-7-10/RESULTS.md), [третьего](../e6-7-11/RESULTS.md) и [четвёртого](../e6-7-12/EXPERIMENTS.md) этапов 1.15. Обычная игра и лаборатория сохранили свои профили по умолчанию. Все изменения текущего баланса включаются явно.

## Выбор

В Research.Lab в режиме города выбрать 1.17, отраслевые циклы P4 и V12. Для контрольного опыта можно поставить V11. У V12 доступны и прежняя 1.16, и ограничение избыточного производства. На панели указан код экономического профиля F, а не ревизия стратегии. Современная сборка с P4 и V12 воспроизводит I. С ограничением складского остатка получится R. Для S включить только дополнительный учёт времени и сбыта перед стройкой. Для T включить только объявления о крупных покупках. Совместное включение всех трёх опций проверено в интерфейсе, оно не входило в экономическую матрицу. P1, P2, P3 меняют темп, H меняет доступность роста и оснастки. График развития агрегирует реальные вводы, выпуск, уровни, накопление опыта и оплаченные товары. В Godot для 1.17 на карточке предприятия показаны нормы рецептов и эффект следующего уровня. При снабжении можно выбрать плановую закупку.

Автономный HTML собирается командой `python3 docs/research/e6-9-1/overview.py DELSK-E6.9.1.html` из опубликованных таблиц. Браузеру не нужны внешние подключения. В первой таблице выбирается выборка, затем отдельно можно просмотреть по периодам конкретный город, владельца и оплаченный ассортимент. В исторических данных отсутствуют некоторые поля, поэтому детальные истории даны для новых запусков. В разделе доходности доступны обе версии сметы по восьми отраслям, семь значений загрузки, пять источников сырья, полный и ограниченный сбыт. Выбор числа открывает расчёт лучшего рецепта в данной точке. Раздел о V уровне сравнивает два продолжения с тика 36 000.

## Условия и происхождение

Long Tract v3, 200 жителей, десять управляемых участников, включая №1, средняя сложность, 300 монет каждому, реальная логистика и движение ×1,2. Основная матрица использует общий исторический список стартовых отраслей. В него не входят электроника и машиностроение. Это отдельное ограничение для проверки появления новых производств. В серии конкуренции список не задан вручную. Здесь используется экономическое распределение движка на соответствующем seed.

| Вариант | Поколение и экономика | Источник |
|---|---|---|
| A | V10, 1.15 supply | C из E6.8.1 |
| B | V11, 1.16 | J из E6.9, trial5 |
| C | V11, 1.16 без нового направления | N из E6.9, trial8, плюс два новых длинных N |
| D | V12, 1.16 | screen, 0116b19d |
| E | V11, 1.17 P4 | verifiedE, повтор после исправления комплектности |
| F | V12, 1.17 P4 | screen, 0116b19d |
| G | V12, 1.17 P2 | screen, 0116b19d |
| H | V12, 1.17 P4, другие цены и опыт | screen, 0116b19d |
| I | V12, 1.17 P4, сохранение цели после стройки | main и long, 24dc4058 |
| R | I с ограничением избыточных серий | stock, stockmore и stocklong, 65eec3bf, для 42 на 24 000 тиков cabfc4c3, для 100 cb59d70a |
| S | I с оценкой текущего портфеля перед стройкой | focus и focuslong, e5cc03cb |
| T | I с оценкой объявлений о крупных покупках перед выкладкой | notice, noticemore и noticelong, 947de6f6 |
| U | T с возможностью сменить пустую полку | rotation, aa8bc2de |

Опыты T и U используют одинаковый флаг, различие определяется ревизией сборки. После точного совпадения трёх пар вернули реализацию T в 54299089. Для повтора U обязательно использовать aa8bc2de.

Пилот F на 271bb6b3 выделен в trial2, чтобы его нельзя было перепутать с F на 0116b19d. Предварительные миры с исправленной впоследствии ошибкой сохранения исключены. По три одинаковых seed используются для скрининга, по пять для подтверждения. Дополнительный 419 выделен в held. Подготовленные активы, направленные проверки и конкуренция не входят в эти средние. У A имеются длинные исторические 100 и 101, у B, C, I, R, S, T — 42 и 100. Среднее длинных A нельзя интерпретировать как парную разницу.

## Воспроизведение

Команды выполняются в Bash из корня. Нужны SDK .NET 10, Python 3.11+ и отдельная пустая папка для результатов. Для продолжительного расчёта оставить свободное место под журналы, DAG и контрольные точки. Число одновременных миров влияет на время, внутри каждого используется один worker. Исходные команды и SHA сборок находятся в cost.json каждого мира, итоговые хеши в [protocol.json](data/protocol.json). Поле commit показывает состояние рабочей копии хоста в момент запуска. При запуске из сохранённой сборки точный идентификатор дают dlls. Дерево и разметка каждой карты сохранены в scenario.json.

~~~bash
D=docs/research/e6-9-1
S="$(mktemp -d)"
dotnet restore src/Research.Runner --locked-mode
dotnet build src/Research.Runner -c Release --no-restore -m:1
export DELSK_RUNNER="$PWD/src/Research.Runner/bin/Release/net10.0/Research.Runner.dll"
python3 "$D/baseline.py"
python3 "$D/cities.py" "$S/main" --jobs 2 I-{42,100,101,137,211,419}-6000-fast
python3 "$D/cities.py" "$S/long" --jobs 2 I-{42,100}-24000-fast I-101-50000-fast
python3 "$D/cities.py" "$S/verifiedE" --jobs 2 E-{42,100,101,137,211,419}-6000-fast
python3 "$D/cities.py" "$S/focus" --jobs 1 S-{42,100,101,137,211,419}-6000-fast
python3 "$D/cities.py" "$S/focuslong" --jobs 2 S-{42,100}-24000-fast
python3 "$D/cities.py" "$S/stock" --jobs 1 R-{42,100,101}-6000-fast
python3 "$D/cities.py" "$S/stockmore" --jobs 1 R-{137,211,419}-6000-fast
python3 "$D/cities.py" "$S/stocklong" --jobs 2 R-{42,100}-24000-fast
python3 "$D/cities.py" "$S/placed" --prepared I-{42,100}-6000-fast
for n in 3 5 10 15
do
  python3 "$D/cities.py" "$S/c$n" --owners "$n" I-{42,100}-6000-fast
  if [ "$n" != 10 ]
  then
    python3 "$D/cities.py" "$S/p$n" --owners "$n" --proportional I-{42,100}-6000-fast
  fi
done
~~~

Для ранних серий сначала собрать Runner в отдельном worktree соответствующей ревизии и задать путь в DELSK_RUNNER. Команды и аналитика запускаются из итогового дерева. В качестве базы N использована именно сборка 96408264. Для 1.16 с экспериментами B и C используются входные файлы прежней серии.

~~~bash
# Runner 96408264
python3 docs/research/e6-9/experiment.py "$S/control" N-{42,100}-24000-fast
# Runner 271bb6b3
python3 "$D/cities.py" "$S/trial2" F-{42,100,101}-6000-fast
# Runner 0116b19d
python3 "$D/cities.py" "$S/screen" {D,F,G,H}-{42,100,101}-6000-fast
# Runner 947de6f6
python3 "$D/cities.py" "$S/notice" --jobs 1 T-{42,100,101}-6000-fast
python3 "$D/cities.py" "$S/noticemore" --jobs 1 T-{137,211,419}-6000-fast
python3 "$D/cities.py" "$S/noticelong" --jobs 2 T-{42,100}-24000-fast
python3 "$D/cities.py" "$S/checkT" --jobs 1 T-42-1250-{fast,scientific} I-42-6000-fast
python3 docs/research/e6-7-12/resume.py "$S/checkT/T-42-1250-fast" "$S/resumedT"
# Runner aa8bc2de
python3 "$D/cities.py" "$S/rotation" --jobs 1 U-{100,42,101}-6000-fast
# Вернуть итоговый Runner. Повторные каталоги используются для сверки сборок
python3 "$D/cities.py" "$S/verify" I-42-1250-{fast,scientific} A-42-6000-fast B-42-6000-fast
python3 docs/research/e6-7-12/resume.py "$S/verify/I-42-1250-fast" "$S/resumed"
python3 "$D/cities.py" "$S/verifyR" R-42-1250-fast I-42-1250-fast
python3 docs/research/e6-7-12/resume.py "$S/verifyR/R-42-1250-fast" "$S/resumedR"
python3 "$D/cities.py" "$S/legacy" {A,B}-42-6000-fast I-42-1250-fast
python3 "$D/cities.py" "$S/recheck" {I,R,S}-42-1250-fast S-42-1250-scientific {A,B,I}-42-6000-fast
python3 docs/research/e6-7-12/resume.py "$S/recheck/S-42-1250-fast" "$S/resumedS"
python3 "$D/cities.py" "$S/final" --jobs 1 {A,B,I,S,R}-42-6000-fast
python3 "$D/cities.py" "$S/final2" --jobs 1 {A,B,I,S,R}-42-6000-fast
python3 docs/research/e6-7-12/resume.py "$S/long/I-42-24000-fast" "$S/route42" --ticks 24000
# До упаковки воспроизвести сравнение маршрутов из PERFORMANCE.md
dotnet build tests/Simulation.Tests -p:DelskDeveloper=true -m:1
JOBS=2 python3 "$D/plants.py" "$S/plants"
python3 "$D/tables.py" --profiles "$S/main/profiles" --plants "$S/plants"
groups=(control verifiedE trial2 screen main long placed c3 p3 c5 p5 c10 c15 p15 stock stockmore stocklong focus focuslong notice noticemore noticelong rotation)
python3 "$D/measure.py" "$S" "${groups[@]}"
python3 "$D/timing.py" "$S" "${groups[@]}"
python3 "$D/horizon.py" "$S"
python3 "$D/combine.py" "$S"
python3 "$D/validate.py" "$S"
python3 "$D/industrial_recovery.py" "$S"
python3 "$D/overview.py" "$S/DELSK-E6.9.1.html"
python3 "$D/package.py" "$S" "$S/primary.zip"
~~~

Для отдельного теста исправления на тике 8771 из архива взять faults/R-42-24000-fast целиком. Получить продолжение командой `python3 docs/research/e6-7-12/resume.py "$S/faults/R-42-24000-fast" "$S/rescue" --ticks 9000`. Для второго случая использовать `python3 docs/research/e6-7-12/resume.py "$S/faults/R-100-24000-fast" "$S/rescue100" --ticks 22120`. Если восстановленные миры есть, validate.py также проверяет полные префиксы трёх журналов. В старых повторах verify и recheck осталась регрессия V10 на кокс. Для сопоставления с архивами A и B берётся повтор legacy на исправленной версии. Отдельные пробы V11 с этой регрессией полностью заменены серией verifiedE.

В корне архива находятся автономная сводка и SHA256SUMS. В report сохранены документы, в report/data — объединённые таблицы. Внешние ссылки на код и предшествующие опыты открывать из дерева PR. В архиве оставлены первичные журналы, входы, решения контроллеров, JSON стендов, проверки и отдельные таблицы групп, без DLL и повторяющихся checkpoint, с контрольными точками двух отказов и последней доступной точкой I на 50 000. [Отдельное восстановление длинного мира и опыт с V уровнем](VALIDATION.md#длинное-сохранение) используют третий аргумент package.py. Для проверки восстановления пересоздать исходный FAST приведённой командой. Ранее опубликованные данные A, B и короткого C читаются из их каталогов в репозитории. Полные таблицы всех рецептов сжаты gzip без потери точности.

## Справочник данных

Ключ нового наблюдения — group и world вместе. Имена миров в повторениях, при разной численности и подготовленном старте могут совпадать. variant соответствует матрице выше. Поля в Minor или с суффиксом Minor в сотых долях монеты. Поля количества — штуки либо тики согласно названию. Для plans и owners единицы подробно описаны в [инвестициях](INVESTMENTS.md). Незаполненные ячейки старого протокола не заменены прогнозами.

| Задача | Таблицы в data |
|---|---|
| До и после, длительности и затраты | recipes_before.csv.gz, recipes_after.csv.gz, cycles.csv, technical.csv |
| Уровни, оснастка и окупаемость | sectors.csv, programs.csv, payback.csv, progression.csv, prepared.csv |
| Сравнение программ | pair.csv, specialization.csv, owners.csv, stages.csv, links.csv |
| Входы и спрос | components.csv, deals.csv, consumption.csv, tenders.csv |
| Реальные производства и оплаты | actual.csv, production.csv, assortment.csv, turnover.csv, items.csv |
| Выбор и отказ | decisions.csv, selling.csv.gz, misses.csv, intents.csv, commissioning.csv, investments.csv, plans.csv.gz |
| Города, конкуренция и финансы | worlds.csv, averages.csv, competition.csv, periods.csv |
| Истории и деятельность | trajectory.csv, owner_periods.csv, activity.csv, intervals.csv |
| Транспорт, работа, производительность | operations.csv, vehicles.csv, staff.csv, times.csv.gz, speed.csv, runtime.csv |
| Воспроизводимость | baseline.json, protocol.json, validation.json, samples.csv, recovery.csv |
| Отдельная пара из сохранения на 36 000 | paired_upgrade.json, paired_owners.csv, paired_items.csv, paired_cash.csv |

В [intervals.csv](data/intervals.csv) у каждого улучшения и смены оснастки в I на 50 000 даны две равные по длительности части до и после ввода, не более 6000 тиков с каждой стороны. Строка со звёздочкой даёт итог. Остальные строки раскрывают его по товару. units относится к данному заводу, elsewhere к другим заводам владельца, ownerPaid и ownerRevenue к продажам всего его бизнеса. Соседние проекты могут иметь пересекающиеся интервалы. Складывать их как отдельную выручку города нельзя.
