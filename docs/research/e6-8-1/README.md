# DELSK · E6.8.1 · предприниматели V10

[Результаты и семь выводов](RESULTS.md) · [Сводные таблицы](TABLES.md) · [Реализация](IMPLEMENTATION.md) · [Производство](PRODUCTION.md) · [Опт](WHOLESALE.md) · [Логистика](LOGISTICS.md) · [Экономика](ECONOMY.md) · [Производительность](PERFORMANCE.md) · [Проверки](VALIDATION.md) · [Дальнейшая работа](NEXT_ITERATION.md) · [PR #172](https://github.com/MaksShelest/Delsk/pull/172)

Контроль — неизменённая программа после E6.7.12. V10 и длительность рецептов подключаются отдельно. В лаборатории выберите новый город, профиль 1.15 со снабжением, карту Long Tract v3 и поколение V10. Для эксперимента с десятью предпринимателями задайте девять NPC и алгоритмическое управление первым участником. Для обычного старта оставьте флажок подготовленного города выключенным. Вариант I запускается через исследовательскую команду ниже.

## Дизайн

| Код | Политика | Движение | Производство | Ставка | Старт |
|---|---|---:|---|---:|---|
| A | V9E из базы #172 | 1,0 | T100 | 100% | обычный |
| B | V10 | 1,0 | T100 | 100% | обычный |
| C | V10 | 1,2 | T100 | 100% | обычный |
| D | V10 | 1,2 | T150 | 80% | обычный |
| E | V10 | 1,2 | T170 | 70% | обычный |
| F | V10 | 1,2 | T170 | 58,82% | обычный |
| G | V10 | 1,2 | T170 | 100% | обычный |
| H | V10 | 1,2 | T100 | 100% | подготовленный |
| I | V10Plan | 1,2 | T100 | 100% | те же активы, координация |
| J | V10 | 1,2 | T150 | 66,67% | обычный |
| K | V10 | 1,2 | T150 | 100% | обычный |
| L | V10 | 1,1 | T100 | 100% | только техническая проверка |

Long Tract v3, 200 жителей, десять владельцев по 300 монет, средняя сложность, стартовые специализации зафиксированы для парного сравнения. Все управляются алгоритмом, голосуют за себя, продолжают после победы. Во всех одиннадцати вариантах используются seed 42, 100, 101, 137, 211. В averages и batches строка complete охватывает все пять городов, а paired сохраняет также предварительный срез на первых трёх. Миры без вмешательств. Подготовленные проверки на отдельных командах в эти выборки не входят.

Ревизия A — `4b85ab04bb730a71b5f985077ed0759529ec86dd`. Для всех остальных миров использованы одни и те же бинарные файлы Runner из `93d6906650eba213d62a402cbddc17e32b24beff`. Дальнейшие изменения касаются клиентского представления, тестов и отчёта. В первичной папке A сохранилось имя E по коду **предыдущей** матрицы, в этой работе A и E различаются. Полные SHA, параметры и команда каждого опыта приведены в [протоколе](data/protocol.json). Абсолютные пути служат записью состоявшегося запуска. Генератор создаёт новые пути.

## Воспроизведение

Из корня репозитория в Bash с .NET 10 и Python 3.11+. Выходные каталоги каждого запуска должны быть отдельными. Скрипт пропустит уже завершённый опыт и сообщит о неполном, не перезаписывая данные. На машине с небольшим количеством памяти уменьшите число одновременных процессов через `--jobs 1`.

```bash
set -eu
export DOTNET_PROCESSOR_COUNT=2
S=$(mktemp -d)
echo "$S"
D=docs/research/e6-8-1
O=docs/research/e6-7-12
build_revision() {
    local tree="$S/src-$1"
    export DELSK_COMMIT=$(git rev-parse "$1")
    git worktree add --detach "$tree" "$DELSK_COMMIT"
    (cd "$tree" && dotnet restore src/Research.Runner --locked-mode &&
        dotnet build src/Research.Runner -c Release --no-restore -m:1)
    export DELSK_RUNNER="$tree/src/Research.Runner/bin/Release/net10.0/Research.Runner.dll"
}
build_revision 4b85ab04
python3 "$O/worlds.py" "$S/control" --jobs 2 E-{42,100,101,137,211}-6000-fast
build_revision 93d69066
python3 "$D/worlds.py" "$S/final" --jobs 3 \
    {B,C,D,E,H,I}-{42,100,101,137,211}-6000-fast {F,G,J,K}-{42,100,101,137,211}-6000-fast
python3 "$D/worlds.py" "$S/final" --jobs 2 \
    C-42-50000-fast C-100-24000-fast C-101-24000-fast
python3 "$D/worlds.py" "$S/proof2" --jobs 1 \
    E-42-1200-fast E-42-1200-scientific L-42-1200-fast
python3 "$O/resume.py" "$S/proof2/E-42-1200-fast" "$S/proof2/resume"
python3 "$O/resume.py" "$S/control/E-42-6000-fast" "$S/proof2/legacy"
python3 "$O/resume.py" "$S/final/C-100-24000-fast" "$S/resumed24"
```

Контрольный срез 6000 сохраняется с шагом 1000, длинные — с шагом 4000, без набора промежуточных снимков для просмотра. Для продолжения храните вместе `recovery.json`, каталог его частей и файл измерений соответствующего тика. Например, после последней записи в мире на 50 000 можно возобновить расчёт до 60 000 командой `python3 "$O/resume.py" "$S/final/C-42-50000-fast" "$S/extension" --ticks 60000`. Новый каталог не должен быть занят.

## Повторный расчёт по первичным данным

В архиве первичных данных есть каталоги `control`, `final`, `proof2`, `resumed24`, `scenarios` и копия `data`. После распаковки задайте `S` равным пути к их общему каталогу. Ленты команд, событий и денег сохранены полностью. Для воспроизведения подготовленных сценариев см. [проверки](VALIDATION.md). Для построения заново первичного ZIP после выгрузки всех сценариев и расчёта данных в каталог репозитория запустите `python3 "$D/package.py" "$S" "$S/archive.zip"`. Следующие команды не меняют опубликованные таблицы в Git.

```bash
D=docs/research/e6-8-1
OUT=$(mktemp -d)
python3 "$D/collect.py" "$S/final" --control "$S/control" --data "$OUT/data"
python3 "$D/tables.py" "$S/final/C-42-6000-fast/run/scenario.json" "$OUT/data"
python3 "$D/strategy.py" "$S" "$OUT/data"
python3 "$D/verify.py" "$S" "$OUT/data"
python3 "$D/dashboard.py" "$OUT/DELSK-E6.8.1.html" "$OUT/data"
```

## Состав данных

| Файлы в [data](data/) | Интерпретация |
|---|---|
| [worlds](data/worlds.csv), [averages](data/averages.csv), [deltas](data/deltas.csv) | По миру, средние по полным и парным выборкам, разности на одном seed. Доли выражены в процентах, дельты долей в процентных пунктах |
| [turnover](data/turnover.csv), [items](data/items.csv), [flows](data/flows.csv), [goods](data/goods.csv) | Платежи, физические объёмы и баланс предметов. Денежные поля minor и fixedMinor даны в сотых |
| [consumption](data/consumption.csv), [misses](data/misses.csv), [city](data/city.csv), [staff](data/staff.csv) | Корзина, диагностика спроса, город, человеко-тики. Наблюдения дефицита могут повторяться |
| [actual](data/actual.csv), [batches](data/batches.csv), [recipe_cost](data/recipe_cost.csv), [service](data/service.csv), [inputs](data/inputs.csv), [kit_inputs](data/kit_inputs.csv) | Фактические партии, затраты, смета рецептов, расход частей и пропуски сырья. В actual зарплата и энергия в сотых. В batches и recipe_cost денежные суммы в монетах, кроме nominalMinor |
| [owners](data/owners.csv), [returns](data/returns.csv), [growth](data/growth.csv), [development](data/development.csv), [expansion](data/expansion.csv) | Касса владельца в сотых, доходность в монетах, изменения активов. В owners поля operatingPerMinute и cashPerMinute в монетах |
| [requests](data/requests.csv), [wholesale](data/wholesale.csv), [funnel](data/funnel.csv), [rejections](data/rejections.csv), [deals](data/deals.csv), [sourcing](data/sourcing.csv), [stages](data/stages.csv) | Заявки, опт, результаты, отклонения и B2B. Номера договоров уникальны внутри мира. В wholesale цена и платежи в сотых, ноль в поле тика означает отсутствие события. В sourcing цены за единицу в монетах. В stages продолжительность суммируется по владельцам, minor и wholesaleMinor в сотых |
| [mixed](data/mixed.csv), [haul](data/haul.csv), [vehicles](data/vehicles.csv), [decisions](data/decisions.csv), [strategy](data/strategy.csv) | Завершённые циклы с двумя грузами, перемещения, простой, оценки и выбранные намерения |
| [periods](data/periods.csv), [owner_periods](data/owner_periods.csv), [speed](data/speed.csv), [validation](data/validation.json) | Независимые интервалы города, накопленные интервалы владельцев, стоимость выполнения, хеши проверок. В periods денежные поля с суффиксом Minor даны в сотых, остальные суммы в монетах |
