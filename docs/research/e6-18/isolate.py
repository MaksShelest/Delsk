"""Две абляции V19. Нужен отдельный каталог для извлечения исходников."""
import argparse
from pathlib import Path
import subprocess
import tarfile


def build(out):
    tree=out/'source'
    tree.mkdir(parents=True)
    ref='b172d2a9'
    with subprocess.Popen(['git','archive',ref,'src','config','global.json','Directory.Build.props',
                           'Directory.Build.targets'],stdout=subprocess.PIPE) as archive:
        with tarfile.open(fileobj=archive.stdout,mode='r|') as t:
            t.extractall(tree,filter='data')
        if archive.wait()!=0:
            raise RuntimeError('git archive')
    source=tree/'src/Agents.Algorithmic/EntrepreneurV2'
    for name,file,left,right in [
        ('outlet','Sales.cs','            if (b.Portfolio?.StockReview','            if (load>0)'),
        ('arrival','Planning/LivingStrategy.cs','        if (b.Portfolio?.StockReview','        foreach (var l in b.Lines.')]:
        path=source/file
        original=path.read_bytes()
        text=original.decode()
        assert text.count(left)==1
        # Сохраняем идентификатор контроллера и формат памяти, убираем только одну ветвь.
        start=text.index(left)
        path.write_text(text[:start]+text[text.index(right,start):])
        try:
            subprocess.run(['dotnet','build','src/Research.Runner','-c','Release','-m:1','-p:NuGetAudit=false',
                            '--output',str((out/name).resolve())],cwd=tree,check=True)
        finally:
            path.write_bytes(original)


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('out',type=Path)
    build(parser.parse_args().out)
