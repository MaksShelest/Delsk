# Воспроизведение E4.5

Для локальной проверки оборудования достаточно [команды приёмки](../../IMPLEMENTATION_REPORT_E4_5.md#аппаратная-приёмка). Ниже описана расширенная лабораторная сверка. Нужны Linux x64, SDK из global.json и чистые каталоги для каждой сборки. Во время замеров запускать только указанную группу.

## Окна

Взять одинаковые точки t1000, t15000 и t19000 по [инструкции E4.4](../e4-4/README.md) вместе с данными экономики. Использовалась та же квота двух CPU, DOTNET_PROCESSOR_COUNT=2, лимит 8 ГиБ. Для повторения использовать отдельные рабочие деревья. Из корня каждого выполнить команды для соответствующей версии. Переменные OLD, NEXT и E44_INPUT должны содержать абсолютные пути вне Git. По умолчанию E44_DIR создаётся при сборке.

```bash
export DOTNET_PROCESSOR_COUNT=2
p=docs/research/e4-4
# 59839f8. Исторические b1000, b15000, b19000, b19r и check-base см. E4.4.
export E44_DIR="$OLD"
python "$p/build.py" base
python "$p/run.py" base 1000 reference45early
python "$p/run.py" base 19000 reference45late

# 891cccf, индексы с прежней последовательной проверкой.
export E44_DIR="$NEXT"
python "$p/build.py" base
python "$p/run.py" base 1000 a1
python "$p/run.py" base 19000 a19
python "$p/build.py" diag
python "$p/run.py" diag 19000 ad19 profile

# eef0365, первый вариант с помощником.
export E44_DIR="$NEXT/c"
python "$p/build.py" base
for t in 1000 19000; do
  for w in 1 2; do DELSK_WORKERS=$w python "$p/run.py" base $t c$w-$t; done
done
for w in 2 1; do DELSK_WORKERS=$w python "$p/run.py" base 19000 c$w-repeat; done

# 6d41e82, в том числе исходные сообщения при повреждении истории.
export E44_DIR="$NEXT/final"
python "$p/build.py" base
for w in 1 2; do DELSK_WORKERS=$w python "$p/run.py" base 15000 c$w-15000; done
DELSK_WORKERS=1 python "$p/run.py" base 1000 solo single600
DELSK_WORKERS=1 python "$p/run.py" base 1000 pair pair
for t in 1000 19000; do
  for w in 2 1; do DELSK_WORKERS=$w python "$p/run.py" base $t f$w-$t; done
done
```

Сборка base использует только отметки времени на границах в копии Runner. Окно после прогрева не включает загрузку, восстановление, сохранение и выгрузку. В [windows.json](windows.json) времена внутри runs в мс, wall в секундах до выхода процессов, память в байтах, phases в мс/тик. Вложенные фазы не суммировать. workRate — число миров, делённое на время тика самого медленного в рабочей части. Одновременность полной группы лучше характеризуют общее число новых тиков и максимум wall. Массивы SHA-256 включают контрольную точку и файлы с детерминированным содержимым. Подробный профиль ad19 отдельно от обычных окон.

## Сверка и полный запуск

```bash
mkdir -p "$E44_DIR/check"
cp "$p/Check.cs" "$p/Check.csproj" "$E44_DIR/check/"
sed -i '/s.SetPaused(false);/a\    s.Engine.ValidationWorkers=int.Parse(Environment.GetEnvironmentVariable("DELSK_WORKERS")!);' "$E44_DIR/check/Check.cs"
dotnet build "$E44_DIR/check/Check.csproj" -c Release --disable-build-servers -m:1 -o "$E44_DIR/verify"
for w in 1 2; do
  DELSK_WORKERS=$w timeout 240 dotnet "$E44_DIR/verify/Simulation.Tests.dll" "$E44_INPUT/t19000.json" "$E44_INPUT/t1000.json" 60 "$E44_DIR/check-$w.json"
  cmp "$OLD/check-base.json" "$E44_DIR/check-$w.json"
done
```

Для полного контроля использован обычный Runner без добавления часов в код. Повторить один раз на чистой сборке из корня проекта через одноразовый каталог, отдельно от рабочей очереди. В исследовании использован SHA 83dc895. После него уточнены сообщения Single на ошибочном состоянии, настройки и диагностика хоста, модельного транспорта и клиента. OLD_LONG — каталог [контроля E4.3](../../IMPLEMENTATION_REPORT_E4_3.md#горизонт-20-000).

```bash
dotnet restore Delsk.sln --locked-mode --disable-parallel -m:1
dotnet build src/Research.Runner -c Release --no-restore --disable-build-servers -m:1
export FULL="$(mktemp -d)"
PYTHONPATH=scripts python - <<'PY'
import os
from pathlib import Path
from research_lab import Lab, read
root=Path(os.environ['FULL'])
lab=Lab(root)
lab.configure(dict(mode='manual',workers=2,cpu=2,worlds=1,memoryMiB=5900))
plan=read(Path('docs/research/e4-3/plan.json'))
lab.enqueue(plan|dict(ticks=20000,timeoutSeconds=1400))
lab.start()
thread=lab.thread
if thread: thread.join()
assert lab.series[0]['jobs'][0]['status']=='succeeded'
PY
python docs/research/e4-5/collect.py --base "$OLD" --current "$NEXT" --old "$OLD_LONG" --full "$FULL" --output "$NEXT/results"
python -m unittest discover -s tests/Research.Lab
python scripts/check_resource_routing.py --output "$NEXT/routing"
python scripts/check_research_model_routing.py --output "$NEXT/replay"
```

## Клиент

Установить Godot 4.7.2 Mono, импортировать ресурсы как в [штатной сборке](../../../scripts/build_h3_targets.py), выполнить locked restore и Debug build проекта Delsk.Client. Для изолированного прогона задать DELSK_GODOT. Сценарий вызывает обычные кнопки, выбирает деревообработку и сохраняет измерения через настройки.

```bash
export XDG_DATA_HOME="$(mktemp -d)"
timeout 110 "$DELSK_GODOT" --headless --path src/Client.Godot --script "$PWD/docs/research/e4-5/profile_game.gd" -- --profile-frames
python scripts/check_resources.py --output "$NEXT/game" --game "$XDG_DATA_HOME/godot/app_userdata/Delsk/performance.json"
```
