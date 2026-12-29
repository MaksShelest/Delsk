# Как повторить E6.7.12

Все миры вычислены на .NET обычными тиками игры. Python запускает Runner, собирает доказательства и сверяет арифметику. Требуются Linux, Git, Python 3.12 и .NET SDK 10.0.401. Для браузера дополнительно нужны Playwright и Chromium. Запуск из корня ветки E6.7.12, рабочий каталог результатов должен находиться за пределами репозитория.

Для нового исследования достаточно собрать текущий Runner и запустить основную матрицу. Эта команда применяет **текущий** код ко всем четырём группам.

```bash
export DOTNET_PROCESSOR_COUNT=2
D=docs/research/e6-7-12
dotnet restore src/Research.Runner --locked-mode
dotnet build src/Research.Runner -c Release --no-restore -m:1
python3 "$D/worlds.py" /tmp/delsk-new --jobs 2
```

## Точный исторический протокол

Для репликации опубликованных данных важны разные ревизии. В том числе сохранена точная программа до исправления прогноза пути. В корне этой ветки используйте следующий сценарий Bash. На каждый проход приходится не более двух одновременных миров. Просмотренные ветки извлекаются из истории PR.

```bash
set -eu
export DOTNET_PROCESSOR_COUNT=2
D=docs/research/e6-7-12
S=$(mktemp -d)
echo "$S"

use_revision() {
    export DELSK_COMMIT=$(git rev-parse "$1")
    local tree="$S/src-$1"
    if [ ! -e "$tree" ]; then
        git worktree add --detach "$tree" "$DELSK_COMMIT"
    fi
    (cd "$tree" && dotnet restore src/Research.Runner --locked-mode &&
        dotnet build src/Research.Runner -c Release --no-restore -m:1)
    export DELSK_RUNNER="$tree/src/Research.Runner/bin/Release/net10.0/Research.Runner.dll"
}

use_revision 490d2601
python3 "$D/worlds.py" "$S/worlds" --jobs 2 {R,A}-{42,100,101,137,211}-6000-fast

use_revision e3a0d70f
python3 "$D/worlds.py" "$S/worlds" --jobs 2 {B,C,D}-{42,100,101}-6000-fast

use_revision c092773e
python3 "$D/worlds.py" "$S/worlds" --jobs 2 {E,P}-{42,100,101,137}-6000-fast E-211-6000-fast
# Отдельный известный отказ старой сборки. Его нет в средних величинах.
if python3 "$D/worlds.py" "$S/worlds" P-211-6000-fast; then
    echo 'Исключённый опыт требует проверки'
else
    grep InvalidProductionReference "$S/worlds/P-211-6000-fast/log"
fi

use_revision c1c62840
python3 "$D/worlds.py" "$S/next" --jobs 2 {E,P}-{42,100,101,137,211}-6000-fast
python3 "$D/worlds.py" "$S/assets" --jobs 1 {R,E,P}-42-1-fast
python3 "$D/worlds.py" "$S/additional" --jobs 1 E-42-420-{fast,scientific} E-42-1200-fast-compact-valley-i6c8c
python3 "$D/worlds.py" "$S/additional" --jobs 2 E-{42,100}-24000-fast
python3 "$D/resume.py" "$S/additional/E-42-24000-fast" "$S/extension/E-42-50000-fast" --ticks 50000

use_revision 389c1cf3
python3 "$D/worlds.py" "$S/final" --jobs 2 {E,P}-{42,100,101,137,211}-6000-fast

use_revision e8b284c4
python3 "$D/worlds.py" "$S/replica" --jobs 1 E-42-420-{fast,scientific} {P,E,L}-42-6000-fast
python3 "$D/worlds.py" "$S/additional" --jobs 1 P-42-24000-fast
python3 "$D/resume.py" "$S/replica/P-42-6000-fast" "$S/release-restore/P-42-6000-fast"
python3 "$D/resume.py" "$S/worlds/A-42-6000-fast" "$S/release-restore/A-42-6000-fast"

use_revision 33dbda80
python3 "$D/worlds.py" "$S/switches" --jobs 1 {T,U}-42-1200-fast
python3 "$D/worlds.py" "$S/post" --jobs 1 {P,E}-42-6000-fast

python3 "$D/summary.py" "$S" --strict
python3 "$D/verification.py" "$S"
python3 "$D/audit.py" "$S"
python3 "$D/trajectory.py" "$S"
python3 "$D/tables.py"
python3 "$D/boxes.py" "$D/data/scenarios" "$S/next/profiles/real-v1-15-supply.json"
```

[Паспорта](data/protocol.json) содержат фактические ревизии Runner, хеши DLL, профиля, конфигурации, памяти и мира, состав игроков и контрольные суммы первичных журналов. Параметр `--ticks` задаёт реальный горизонт независимо от значения по умолчанию в шаблоне контроллеров. Измерения времени, машинные пути, метаданные сеанса и байты сборок зависят от окружения. Сверяйте экономические результаты и хеши состояния. Обычная и подготовленная группы имеют разные конфигурации.

Пилот `worlds/E,P` и поправка `next/E,P` не входят в главные результаты. Сравнение — в [corrections.csv](data/corrections.csv). Для отдельного извлечения используйте `summary.py "$S" --preliminary --dest "$S/before"` или `--terminal --dest "$S/terminal-results"`. Входы D10 и S11 для [dairy.py](dairy.py) берутся из контрольных прогонов [E6.7.11](../e6-7-11/README.md). Путь к родителю каталогов `D/C-42-6000-fast/run` и `S/C-42-6000-fast/run` (аналогично 100 и 101) передаётся первым аргументом. Скрипт проверяет совпадение всех трёх S11 с A.

```bash
use_revision 490d2601
PREVIOUS="$S/previous"
# Если прежних журналов нет, создайте шесть миров в новом каталоге.
python3 "$D/dairy.py" --recreate "$PREVIOUS"
python3 "$D/dairy.py" "$PREVIOUS" "$S/worlds" "$S/final"
```

## Продолжение и сохранность

Каждый процесс пишет отдельный каталог. После успеха код выхода, CPU, RSS и длительность хранятся в `cost.json`. Повтор очереди пропускает готовые выходы, занятый незавершённый каталог оставляет нетронутым. Для другой ревизии используйте новый каталог. При сбое одного мира остальные задания продолжаются. Сводка проверяет завершение, тики, источники, товарный баланс, деньги, потребление и B2B. Нельзя запускать её с отключёнными проверками Python.

Короткие миры сохраняются с интервалом 1 000, длинные с интервалом 4 000, при продолжении с интервалом 3 000 тиков. Сохраняйте `recovery.json`, соседние части, историю экономики, `controllers.json`, `game.json` и `cost.json` вместе. Последняя точка может предшествовать концу прогона. Укажите целевой тик, не приращение. Пример для отдельной попытки после остановки длинного прогона, когда уже есть его первая точка.

```bash
use_revision c1c62840
python3 "$D/resume.py" "$S/extension/E-42-50000-fast" "$S/retry/E-42-50000-fast" --ticks 50000
```

Для промежуточных веток используйте бинарник, которым создано сохранение. В `e8b284c4` возвращена совместимость со старой стабильной схемой. Промежуточный набор полей архивов этого PR до правки не следует использовать как постоянный формат. Восстановление продолжает решения контроллеров. Replay повторяет уже записанные команды. `final-state.json` предназначен для осмотра.

## Балансировочные проверки

Оба опыта ограничивают выпуск любой отрасли. Применяйте каждый вариант к чистой версии контроллера в отдельной копии. Варианты не входят в главную матрицу. Таблица сравнения использует завершённые миры `final` из исторического протокола. Рецепты и деньги одинаковы.

```bash
for test in guard buffer
do
    patch=stock
    if [ "$test" = buffer ]; then patch=buffer; fi
    tree="$S/$test-source"
    git worktree add --detach "$tree" 33dbda80
    git -C "$tree" apply --unidiff-zero "$PWD/$D/$patch-trial.patch"
    (cd "$tree" && dotnet restore src/Research.Runner --locked-mode &&
        dotnet build src/Research.Runner -c Release --no-restore -m:1)
    export DELSK_RUNNER="$tree/src/Research.Runner/bin/Release/net10.0/Research.Runner.dll"
    export DELSK_COMMIT="33dbda80+$patch-test"
    python3 "$D/worlds.py" "$S/$test" --jobs 2 {P,E}-42-6000-fast {P,E}-100-6000-fast {P,E}-101-6000-fast
    if [ "$test" = buffer ]; then
        python3 "$D/worlds.py" "$S/$test" --jobs 1 {P,E}-137-6000-fast {P,E}-211-6000-fast
    fi
done
python3 "$D/stock_trial.py" "$S"
```

Сценарии с контролируемой начальной позицией получены отдельно командами из [проверок](VALIDATION.md). В репозиторий включены компактные сводки и паспорта. Большие журналы создаются в каталоге результатов вне Git.

## Повторный расчёт по первичным данным

В отдельном архиве `DELSK-E6.7.12-primary.zip` сохранены входы и журналы для проверки итоговых таблиц. Распакуйте в новый каталог вне репозитория. Сводка проверяется без .NET по извлечённым данным. Используйте ту же версию Python и код из PR. В архиве сохранены относительные пути каталогов, в том числе `previous` для D10 и S11. Абсолютные пути внутри исторических команд описывают среду исследования. Для нового запуска используйте генератор команд выше.

```bash
D=docs/research/e6-7-12
RAW=$(mktemp -d)
python3 -m zipfile -e /workspace/DELSK-E6.7.12-primary.zip "$RAW"
python3 "$D/recheck.py" "$RAW"
python3 "$D/dashboard.py" /tmp/DELSK-E6.7.12.html
```

Для просмотра HTML достаточно браузера. Все строки загружаются из встроенных данных при открытии. В готовую страницу не включены закрытые состояния контроллеров. Для первичной проверки используются большие журналы за пределами Git, в том числе контрольные точки продолженного мира, входы для сверки архивов и восстановлений. Архив рассчитан на воспроизведение анализа и выбранных продолжений. Полный каталог телеметрии каждого запуска создаётся повторным запуском.
