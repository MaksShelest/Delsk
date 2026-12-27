# E6.11. Управление бизнесом

База b3250a3e содержит принятый PR #174. Контроллер V13 использует общее исполнение V12. Память нового поколения сохраняется отдельно. Исходный контроль воспроизводится [по протоколу E6.10](../e6-10/README.md).

Варианты для последовательного сравнения задаёт исследовательский Runner. Форма лаборатории использует итоговый вариант. Управление занятостью и ростом проверяется с B, выбор участка с C, контроль снабжения с D, маршруты с E, сравнение закупок с F. Пример для Linux из корня проекта

```bash
dotnet build src/Research.Runner -c Release
python3 docs/research/e6-10/bench.py /tmp/C42 --policy V13 --stage C --ticks 10000 --interval 0 --decision-journal strategic --revision "$(git rev-parse HEAD)"
dotnet test tests/Simulation.Tests -c Release --filter PortfolioTests
```
