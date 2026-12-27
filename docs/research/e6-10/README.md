# E6.10. Устойчивость длинной симуляции

Контроль A начинается на 464dcb95938c56973df956e78ba1733ab73c40e6 (включает PR #173).
Внешний архив 1aefb21cb6 недоступен. Его показатели из задания служат ориентиром.
Для измерений используется Release .NET 10 на Linux. Из корня дерева соответствующей версии выполните

```bash
dotnet build src/Research.Runner -c Release
DOTNET_PROCESSOR_COUNT=2 python3 docs/research/e6-10/bench.py /tmp/delsk-A42 --revision "$(git rev-parse HEAD)"
```

Сценарий long-tract-v3, 10 NPC и алгоритм вместо человека, V12 standard, seed 42, Medium, 300 монет, 220 жителей, Real 1.17, 1×, FAST с продолжением после победы. Один мир на процесс. Скрипт сохраняет точную команду и SHA-256 библиотек, CPU, RSS и полное время в cost.json. Каталог назначения должен быть новым. Профиль генерируется Runner из базового I4. Период сохранений для сравнения 10 000 тиков, без отдельных снимков инспектора. Это отличия от локального стенда. Для других серий задаются --seed, --ticks, --interval (0 без сохранения), --mode, --load. Оставшиеся параметры передаются Runner.
## Как повторить

В разделе «Экономика города» загрузите [lab.json](lab.json). Это явные настройки 1.17 P4, прямых переговоров и предзаказов, прогноз на три периода с уверенностью 55 без ограничения базовой ценой. По умолчанию AnnouncedRetail, LimitSurplus, Specialize и SeparateTrips выключены. Контроллеры в форме и эффективные параметры подтверждаются resolved-settings.json. В лаборатории дополнительно включены точки просмотра 3D. Для чистого измерения времени используйте Runner.

Для исходной версии соберите 464dcb95 в отдельном дереве, вызовите bench.py из этой ветки, находясь в корне исходной версии. В контроле A не передавайте новый параметр дневника. В текущей сборке можно также задать --legacy для сравнения движения без отката оптимизаций. Для нового мира команды из корня проекта выглядят так.

```bash
export DOTNET_PROCESSOR_COUNT=2
research=docs/research/e6-10
python3 "$research/bench.py" /tmp/F42 --revision "$(git rev-parse HEAD)" --decision-journal strategic
python3 "$research/bench.py" /tmp/resumed --revision "$(git rev-parse HEAD)" --decision-journal strategic --load /tmp/F42/recovery.json --interval 0 --ticks 70000
python3 "$research/bench.py" /tmp/off --revision "$(git rev-parse HEAD)" --decision-journal off --ticks 10000 --interval 0
python3 "$research/bench.py" /tmp/on --revision "$(git rev-parse HEAD)" --decision-journal strategic --ticks 10000 --interval 0
python3 "$research/study.py" /tmp/report /tmp/F42 /tmp/resumed /tmp/off /tmp/on
```

Сохранения делаются до целевого тика. Для непрерывного контроля на t70 000 последняя плановая точка t60 000. Проверяйте recovery-times.jsonl и предупреждения run-progress.json. Для отдельных запусков на 100 и 101 задайте --seed, --ticks 10000 и --interval 0. Для проверки эквивалентности сопоставьте stateHash и controllerStateHash, а не только деньги. См. [движение](MOVEMENT.md), [профиль](PERFORMANCE.md), [архив](CHECKPOINTS.md), [дневник](DECISION_JOURNAL.md).
## Разбор первичных данных

```bash
python3 docs/research/e6-10/notice.py /tmp/report /tmp/F42
```

[study.py](study.py) сверяет балансы завершённых миров с целым числом интервалов по 10 000. Отрезки после загрузки добавляет в таблицы времени и хешей. Поддержано раздельное сжатие gzip для больших файлов. bench.py сохраняет небольшие motion-N.json до ротации диагностического снимка. Если точки нет, точное число длительных ожиданий на границе может быть неизвестно. В atLeast1000 тогда подставляется нижняя граница по непрерывавшимся до конца ожиданиям. При наличии фактического снимка она равна точному значению.

[notice.py](notice.py) читает решения из decisions.dag.zip, приватный архив нельзя подменять итоговой сводкой ZIP. Для миров без дневника остаётся таблица сохранённых ходов. Денежные результаты study.py приведены в монетах. В examples.csv поля с ценами в сотых долях монеты. Данные и трактовки см. в [диагностике рынка](MARKET_DIAGNOSTICS.md).
## Полный запуск через очередь

В Linux из чистого рабочего дерева с установленной лабораторией запустите следующие команды. В качестве каталога назначения нужен новый каталог с местом под всю историю. Сценарий в lab.json задаёт также интервал 10 000. Код [lab_run.py](lab_run.py) оформляет тот же вызов Lab.enqueue и сохраняет измерения рядом с результатами. Ссылка run не дублирует данные. Параметры на каждом запуске проверяются по resources.json и resolved-settings.json.

```bash
export DOTNET_PROCESSOR_COUNT=2
research=docs/research/e6-10
python3 "$research/lab_run.py" /tmp/I42
python3 "$research/study.py" /tmp/report /tmp/I42
python3 "$research/notice.py" /tmp/report /tmp/I42
point=$(find /tmp/I42/lab -name 1-world.save.json -print -quit)
python3 "$research/bench.py" /tmp/IR --revision "$(git rev-parse HEAD)" --load "$point" --ticks 70000 --interval 0 --decision-journal strategic
python3 "$research/study.py" /tmp/reload-report /tmp/IR
```

Брать скрипты измерений можно из итоговой ветки, а вызывать из корня зафиксированной ревизии исследования. Для B и C отсутствует параметр дневника. Серии без checkpoint используют --interval 0. Для проверки Eon20 и Eoff20 нужно сохранить весь комплект точки E на t20 000 до её ротации. Конечный тик продолжения 25 000. Для проверки расширенного режима Hx используется --ticks 1250 --interval 1000 --decision-journal extended, у HxR при загрузке той же точки --interval 0.

Доступны [справочник таблиц](data/README.md) и [разбор бездействия](NPC_INACTIVITY.md). Исходная версия с прежней торговлей и движением задаётся отдельной сборкой A. Флаг --legacy в сборке I сохраняет динамические коллизии, но включает техническую правку источника деталей V12.
Для опытов одинаковой версии с тем же дневником можно сверить журналы, бухгалтерскую книгу, события, финальное состояние, диагностику и граф наблюдений. При сравнении разных режимов журнал исключается только явным --no-journal. Наличие отдельной точки 3D может добавить в конец таблицы узлов графа пустые записи. [compare.py](compare.py) сравнивает содержимое страниц всех ходов и все узлы, допускает только разное число пустых позиций в конце.

```bash
python3 docs/research/e6-10/compare.py /tmp/I42 /tmp/IR /tmp/matches.csv
```
