# Демонстрация переговоров и поставки

Основа `c9e0154895a0427a9ac979b422f5cd79f6f04c95`, `master` после PR #115.
Сценарий `negotiation-demo`, seed **42**, два штатных алгоритмических
контроллера. Из главного меню Godot нажмите **«Демонстрация сделки»** →
**«Запустить»**. Рядом с лентой видны оба участника и их перемещение.
**«Пауза»** останавливает активное время, лента остаётся прокручиваемой.
**«С начала»** создаёт новый экземпляр этого сценария на t0. Полный показ
завершается на t105.

## Условия и ход сделки

У обоих NPC готовые лавки, по 200 монет и свободное место в рюкзаках.
У мельника пустой вход. У фермера собственный участок с запасом восьми
единиц зерна. Фермер сам добывает его и идёт к входу мельницы в обход
препятствия. Планирование пути, загрузка входа, частичная приёмка и денежные
проводки выполняются Core. Стартовая ставка мельницы составляет 0,15 монеты.
Базовая цена зерна 3,00, порог продажи фермера 3,60, предел покупки
мельника 3,75. Это настройки отдельного демонстрационного мира.

| Тик | Применённое действие | Результат |
| ---: | --- | --- |
| 1 | Мельник отправляет `ProposeTrade` | v1, зерно × 8 по 3,00, срок поставки 100 секунд |
| 2 | Фермер отправляет `CounterTrade` | v2, зерно × 8 по 3,60, срок поставки 100 секунд |
| 3 | Мельник отправляет `AcceptTrade` для v2 | Договор #1013, 28,80 монеты внесены на счёт эскроу, доставить до t103 |
| 20 | Core завершает ручную добычу | 8 единиц зерна у фермера |
| 21–73 | Фермер выполняет `MoveTo` | «В пути», затем прибытие к мельнице |
| 74–77 | Фермер выполняет `DeliverContract` | Четыре приёмки по 2 единицы и четыре проводки по 7,20 монеты |
| 76–81 | Мельница возобновляет выпуск | Из 6 единиц зерна выпущено 8 единиц муки, ещё 2 единицы зерна во входе |

Деньги фермера выросли с 200,00 до 228,80 монеты. К t105 мельник также
продал столице 4 единицы муки за 36,00. Лента строится из применённых
событий, принятая версия берётся из события согласия. Статус оплаты
учитывает только `DeliveryReceived`, связанный с идентификатором договора.

Во время первого прогона мельник успел выставить публичную заявку на
тот же товар между предложением и встречной версией. Открытая заявка
обнулила потребность в расчёте контроллера и вызвала отказ. Политика
теперь ждёт закрытия собственного частного запроса по товару прежде, чем
публиковать дублирующую заявку. Обычные наблюдения и публичный журнал
сохраняют свои ограничения: третьему участнику условия не выдаются.
Лента доступна в отдельной сцене с одним встроенным сценарным миром.

## Воспроизведение

Из корня репозитория, после установки SDK из `global.json` и Godot .NET 4.7.2:

```sh
dotnet restore src/Research.Runner --locked-mode
dotnet build src/Research.Runner -c Release --no-restore
runner=src/Research.Runner/bin/Release/net10.0/Research.Runner.dll
scenario=scenarios/negotiation-demo.json
controllers=scenarios/negotiation-demo-controllers.json
dotnet "$runner" --scenario "$scenario" --controllers "$controllers" --script baseline --ticks 105 --output artifacts/negotiation-demo
python3 scripts/verify_negotiation_demo.py artifacts/negotiation-demo

dotnet restore src/Client.Godot/Delsk.Client.csproj --locked-mode
dotnet build src/Client.Godot/Delsk.Client.csproj -c Debug --no-restore
godot --headless --path src/Client.Godot --import
godot --path src/Client.Godot -- --windowed --trade-demo-report "$PWD/artifacts/negotiation-window.json"
python3 scripts/verify_negotiation_demo.py artifacts/negotiation-demo --godot-report artifacts/negotiation-window.json
```

Дождитесь t105 перед сравнением. Ключ `--trade-demo-report` записывает
текст ленты и итоговый хеш оконного экземпляра в указанный JSON.

### Дополнительный гибридный проход

```sh
dotnet "$runner" --scenario "$scenario" --controllers "$controllers" --script hybrid --model-mode off --ticks 105 --output artifacts/negotiation-hybrid-off
python3 scripts/verify_negotiation_demo.py artifacts/negotiation-hybrid-off

cat > artifacts/negotiation-ollama.json <<'JSON'
{"policy":{"minimumIntervalTicks":1,"applyDelayTicks":2,"decisionTtlTicks":2,"budgetPeriodTicks":120,"maximumRequestsPerPeriod":4},"runtime":{"queueCapacity":2,"timeoutMilliseconds":500},"ollama":{"endpoint":"http://127.0.0.1:11434/","model":"qwen3.5:4b"}}
JSON
dotnet "$runner" --scenario "$scenario" --controllers "$controllers" --script hybrid --model-mode ollama --model-config artifacts/negotiation-ollama.json --model-wait true --ticks 105 --output artifacts/negotiation-hybrid-backup
python3 scripts/verify_negotiation_demo.py artifacts/negotiation-hybrid-backup
```

Hybrid с отключённой моделью повторил базовый хеш. Во втором гибридном
проходе Ollama на 127.0.0.1:11434 была недоступна. Runner зарегистрировал
5 запросов и 5 решений штатного алгоритма с причиной `ModelUnavailable`.
В том же сценарии этот источник принял v2 на t6 и доставил 8 единиц по
3,60 за 28,80 монеты на t80. Успешных ответов модели было 0.

## Оконная сверка

Показ запущен через кнопку главного меню в Godot .NET 4.7.2 в X11
с программным OpenGL, окно 1440 × 900. До t105 прошло 116 секунд
вместе с паузой. Два снимка, сделанные на паузе с интервалом 3 секунды,
совпали побайтно. После завершения лента прокрутилась к запросу v1,
«С начала» вернуло t0 и очистило ленту.

Номера событий и итоговый хеш в отчёте окна совпали с Research.Runner.
Сверены принятие **v2**, **8 единиц**, **3,60 монеты за единицу**, срок
**t103**, завершение на **t77** и **28,80 монеты** в четырёх проводках.
33 целевых xUnit прошли, включая проверку приватности со стороны
наблюдателя, денег, выпуска и реплея команд. В оконном журнале было
предупреждение драйвера о VSync.

[Переговоры и дорога](verification/negotiation-demo/in-transit.png) ·
[После расчёта](verification/negotiation-demo/settled.png) ·
[Текст ленты](verification/negotiation-demo/window.json) ·
[Сверка с Core и гибридный проход](verification/negotiation-demo/checks.json).
