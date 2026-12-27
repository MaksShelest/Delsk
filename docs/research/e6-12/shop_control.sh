#!/usr/bin/env bash
# Контрольная развилка на отдельной копии. В игровую сборку переключатель не попадает.
set -euo pipefail
stage="$1"
source_save="$2"
result="$3"
revision=add329ab0a314dbf1f53ac6e04ad9bd0b095b980
mkdir "$stage"
git archive "$revision" | tar -xf - -C "$stage"
python3 - "$stage" <<'PY'
from pathlib import Path
import sys
path=Path(sys.argv[1])/'src/Agents.Algorithmic/EntrepreneurV2/Market/ShopDevelopment.cs'
text=path.read_text()
proposal='if (best!=null && b.Memory.Proposals.Count<32) b.Memory.Proposals.Add(best);'
assert text.count(proposal)==1
path.write_text(text.replace(proposal,'// Контроль. Не предлагать улучшение лавки ни одному участнику.'))
PY
(
  cd "$stage"
  dotnet restore src/Research.Runner --locked-mode
  dotnet build src/Research.Runner -c Release --no-restore -o runner
)
python3 docs/research/e6-12/run.py "$result" H --ticks 70000 --interval 0 --load "$source_save" \
   --dll "$stage/runner/Research.Runner.dll" --revision "$revision-no-shop-proposal"
