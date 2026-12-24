"""Полный и ускоренный режимы и восстановление памяти контроллера."""
from pathlib import Path
import sys
from run_matrix import measure
from check import compare,resume

if __name__=='__main__':
    target=Path(sys.argv[1]).resolve()/'D'
    for mode in ('fast','scientific'):
        measure(target,'C-42-300-'+mode)
    compare(target/'C-42-300-fast/run',target/'C-42-300-scientific/run')
    resume(target)
