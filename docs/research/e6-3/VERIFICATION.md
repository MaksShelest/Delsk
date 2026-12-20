# Проверка и воспроизведение

## Исходные условия

Base `6ce2715dfecaf77743321cf5825f2692f1612d78` — принятие [#153](https://github.com/MaksShelest/Delsk/pull/153) в master. Контрольная сборка вынесена до изменения политики. Сборка C соответствует `0dbbdcd464fe1921ee02e9968bb114c1a603c564`. Последний код C+ — `333d234efe8eb18bb891269e8aaf2de11dd94c1a`. Коммиты анализа и описания после него не меняют симуляцию.

Для всех R и P заданы обычный старт Long tract V3, real-economy-v1-8, Medium, интервал решения 5, резерв 60, алгоритмическое управление первым участником, голос за себя, продолжение после победы, Normal, сжатая индексированная история, диагностические срезы и recovery через 1 000 тиков. Применяется фактическая стартовая специализация. Seed 713 выбран до независимой пробы. Каждый идентификатор R задаёт один мир.

| Группа | Seed | Всего мест | Тиков на мир | Изменение |
|---|---:|---:|---:|---|
| R1 / R2 / R3 | 42 | 7 | 15 000 | A / B / C |
| R4 / R5 / R6 | 100 | 6 | 7 000 | A / B / C |
| R7 / R8 | 713 | 7 | 7 000 | A / C |
| R9 / R10 | 42 | 10 | 7 000 | На нечётных местах A / C, на чётных C / A |
| P1 / P2 | 42 | 7 | 7 000 | 420c9e0 / 809cd36 |
| P3 | 42 | 7 | 6 500 | 717baba |
| P4 | 100 | 6 | 5 000 | efa8cfb |
| F1 / F2 | 42 / 100 | 7 / 6 | 250 | Загрузка из R3 t13000 и R6 t5000, код C+ |

Сумма по четырём группам R — 94 000. С пробами P — 119 500, с F — **120 000**. Стоимость процессов R и P в сумме 2 259,856 с, F — 48,894 с. Это не время по часам из-за параллельной работы процессов. Тестовые фикстуры, smoke и анализ готовых данных не относятся к исследованиям.

Перед записью таблиц [агрегатор](../../../scripts/e63_results.py) сверяет configHash, полный сценарий, параметры всех контроллеров, состав и порядок стартовых отраслей, позиции, ресурсы, профиль, рантайм и t0. На t0 два добавленных пустых поля до первой оценки труда эквивалентны отсутствующим. Для A и B проверены одинаковые DLL, для C и смешанных — второй одинаковый набор. Отличия внутри группы заведомо включают выбранное поколение и для C новую сборку с наблюдением труда. По R4 совпали configHash, состояние мира, состояние контроллеров и SHA-256 диагностики с историческим M3 E6.2. Манифест содержит хеши DLL измеренных экземпляров. Другой путь сборки и метаданные Git могут влиять на двоичный файл.

## Команды

Запуск из корня ветки с отчётом, в чистом каталоге артефактов. Требуются .NET 10 и Python 3. Сборка проверена с SDK 10.0.401 на Linux. Исходная ревизия B не содержит этих скриптов, поэтому они запускаются из текущего дерева с явно заданной DLL.

~~~bash
set -eu
export DOTNET_PROCESSOR_COUNT=2
base=6ce2715dfecaf77743321cf5825f2692f1612d78
matrix=0dbbdcd464fe1921ee02e9968bb114c1a603c564
final=333d234efe8eb18bb891269e8aaf2de11dd94c1a
root="$PWD/artifacts/e63"
out="$PWD/artifacts/e63-report"
trees="$(mktemp -d)"
build_revision() {
    git worktree add --detach "$trees/$1" "$1"
    (cd "$trees/$1" && dotnet restore Delsk.sln --locked-mode -m:1 &&
        dotnet build src/Research.Runner -c Release --no-restore -m:1)
}
runner_path() {
    printf '%s/%s/src/Research.Runner/bin/Release/net10.0/Research.Runner.dll' "$trees" "$1"
}
build_revision "$base"
build_revision "$matrix"
build_revision "$final"
python3 scripts/e63_run.py "$root" "$(runner_path "$base")" "$base" R1 R2 R4 R5 R7
python3 scripts/e63_run.py "$root" "$(runner_path "$matrix")" "$matrix" R3 R6 R8 R9 R10
mkdir -p "$out"
python3 scripts/e63_finish.py "$root" "$out/branches.json" --dll "$(runner_path "$final")" --revision "$final"
~~~

Диагностические пробы нужны только при воспроизведении полной истории исправлений. Рабочие деревья используют ревизии из истории этой ветки.

~~~bash
for short in 420c9e0 809cd36 717baba efa8cfb
do
    rev=$(git rev-parse "$short")
    build_revision "$rev"
done
PYTHONPATH=scripts python3 - "$trees" "$root" <<'PY'
from pathlib import Path
import subprocess,sys
from e63_run import run
for name,short,seed,count,horizon in [
    ('P1','420c9e0',42,7,7000),('P2','809cd36',42,7,7000),
    ('P3','717baba',42,7,6500),('P4','efa8cfb',100,6,5000)]:
    revision=subprocess.check_output(['git','rev-parse',short],text=True).strip()
    dll=Path(sys.argv[1])/revision/'src/Research.Runner/bin/Release/net10.0/Research.Runner.dll'
    run(Path(sys.argv[2]),name,dll,revision,(seed,count,'V2',horizon))
PY
python3 scripts/e63_results.py "$root" "$out"
python3 scripts/e63_cases.py "$root" "$out"
python3 scripts/verify_results.py "$root"/R*/run "$root"/F*/run
python3 scripts/e61_package.py "$root/R3/run" "$root/R3/economy.zip" --checkpoint-interval 1000
~~~

Проверка внешних ZIP при наличии обоих оригиналов — `python3 scripts/e63_owner.py V1.zip V2-partial.zip --root artifacts/e63 > artifacts/e63-report/owner.json`. Имена здесь обозначают пути к исходным файлам. Завершённые архивы и журналы в Git не входят.

## Регрессия

| Проверка | Результат |
|---|---|
| Restore locked и Release Delsk.sln | Успех, итоговая сборка без ошибок и предупреждений |
| 15 классов Simulation.Tests, Release | 240 тестов, 0 ошибок, 0 пропусков. Исполнение 118,061 с |
| Лаборатория / Checks | 206 / 52 теста прошли |
| Chromium 154 | Проверка формы городского исследования прошла |
| verify_results | 10 из 10 миров R и обе развилки F прошли сверку денег, потоков товаров, занятости, перевозок, сделок и выборов |
| Экономический архив R3 | Статус ready, 502 среза экономики, 15 строк миграции, 105 производственных окон, 513 строк рейсов с открытыми |
| Godot 4.7.2 .NET Linux | Debug и ExportRelease собраны. 99 импортированных ресурсов проверено. Smoke и сравнение с Runner прошли, включая восстановление голосования, оборота товаров и незавершённых партий. Проверено 5 сборок, отладочный интерфейс в ExportRelease отсутствует. |

~~~bash
dotnet restore Delsk.sln --locked-mode -m:1
dotnet build Delsk.sln -c Release --no-restore -m:1
args=()
for cls in EntrepreneurTests EnterpriseFlowTests EnterpriseReviewTests IndustrialLaborTests \
    TrafficRecoveryTests ControllerTests E611Tests E61RouteTests E61CheckpointTests E61HashTests \
    Industry17Tests HybridControllerTests FreeTradeTests ExpansionD2Tests CheckpointTests
do
    args+=(-class "Simulation.Tests.$cls")
done
dotnet tests/Simulation.Tests/bin/Release/net10.0/Simulation.Tests.dll -noLogo -noColor -maxThreads 1 "${args[@]}"
python3 -m unittest discover -s tests/Research.Lab -v
python3 -m unittest discover -s tests/Checks -v
python3 scripts/check_research_city_ui.py --output artifacts/city-ui --chromium /usr/bin/chromium
~~~

Для Godot использованы команды подготовки ресурсов, импорта, повторного использования кеша, `--headless --smoke`, verify_platform_probe и AssemblyAudit из [platform.yml](../../../.github/workflows/platform.yml) с Linux-бинарником. Подтверждены 62 основных контрольных точки, 40 выборных, 120 поддержки, 81 физическая, 220 торговли и 609 пищевой цепочки. Windows и Android локально не проверены.

### Покрытие 25 ситуаций

| Пункты | Наблюдаемый результат и тест |
|---|---|
| 1–4, 6–7 | EnterpriseFlowTests. Срок двух потребителей, комплект, резерв места, частичная польза, реальный груз на маршруте, задержка и незапущенная доставка |
| 5, 8–10 | EntrepreneurTests, EnterpriseReviewTests. Реальная закупка и потребление коробок в Core, заполненный склад, возврат к вывозу после временного отказа, прерванный путь с упакованной техникой |
| 11–16 | EnterpriseFlowTests, EnterpriseReviewTests. Покупка, размещение, работа и доставка с загрузкой на ходу, выбор другого участка при истощении, цена высвобождаемого времени, срочность по остатку работы и физический износ |
| 17–19 | EnterpriseReviewTests, ExpansionD2Tests. Изменение маржи и запаса при том же опыте, настоящая отмена подготовки через Core после восстановления. Ввод дополнительных линий прослежен в R3 |
| 20–21 | EntrepreneurTests, EnterpriseReviewTests. Раздельные часы, завершение после остановки, отсутствие циклического переключения на тот же дефицит. Продолжения F1 и F2 |
| 22 | IndustrialLaborTests и test_migration.py. Допуск, временная нехватка, отказ, предел, агрегация и отсутствие исторических данных |
| 23–24 | Сохранение ожидаемой разгрузки, проекта, движения, рейса. В смешанной реальной партии совпали ленты команд, хеши мира и памяти после загрузки, состояние после replay |
| 25 | Исторические ControllerTests и HybridControllerTests, полное совпадение R4 с M3 по четырём проверяемым полям |

Изолированные тесты цены, ограничений и выбора используют изменённые копии наблюдений. Интеграционные тесты команд и продолжения используют Simulation.Core. Выбор новой площадки не равнозначен сквозному тесту полного перевода удалённой техники, этот риск оставлен открытым.

### Отклонения и CI

При разработке первая сборка P2 остановилась до тиков из-за имени локальной переменной CS0136, исправлено в 809cd36. Проверка частичной упаковки обнаружила преждевременную разгрузку единичного расходника, условие уточнено и тест прошёл. В одном параллельном билде был повтор копирования MSB3026. Для Chromium первая команда с относительным именем бинарника не запустилась, повтор с полным путём прошёл. В агрегаторе устранены два несовпадения схемы — отсутствующие поля fundedJobs старого экспорта и пустые значения до первой оценки. Старые измерения сохранены пустыми.

У принятого #153 на e3b694a завершились успешно [Core](https://github.com/MaksShelest/Delsk/actions/runs/50648529206), [H2](https://github.com/MaksShelest/Delsk/actions/runs/50648528847), [H3](https://github.com/MaksShelest/Delsk/actions/runs/50648528809) и [Godot](https://github.com/MaksShelest/Delsk/actions/runs/50648528801). На базовом merge-коммите успешны [Core](https://github.com/MaksShelest/Delsk/actions/runs/50650095797) и [H2](https://github.com/MaksShelest/Delsk/actions/runs/50650095738). Это результаты базы. Состояние новых проверок следует смотреть у конкретного SHA в Draft PR. Критерии не менялись.

### Таймаут в первой отправке #154

В [первой проверке unit](https://github.com/MaksShelest/Delsk/actions/runs/50662971572/job/156329654470) на `162e620` первая группа остановлена по времени через 120,115 с. Воспроизведение той же команды локально дало 120,033 с. Оба раза `checks/tests.json` содержит код 124, до итогового TRX дело не дошло. На [базовом master](https://github.com/MaksShelest/Delsk/actions/runs/50650095797) та же группа занимала 117,699 с, в том числе тесты советника 20,1 с и предпринимателя 10,5 с. Группа моделей занимала 18,908 с.

В том же наборе `previous` четыре класса с проверками контроллеров назначены существующей группе `-models` — AdvisoryModelTests, EntrepreneurTests, EnterpriseFlowTests, EnterpriseReviewTests. Проверка распределения дополнена, все 52 теста Checks прошли. Локально первая группа после перераспределения прошла за 98,401 с, 715 тестов без пропусков. Сохранены 11 групп, лимиты 120 с на группу Release и 780 с на задачу, контроль полноты, отсутствие пересечений и запрет пропусков. Файлы workflow не менялись. [Последняя проверка #154](https://github.com/MaksShelest/Delsk/pull/154/checks) относится к текущей вершине ветки.
