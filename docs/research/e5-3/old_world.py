"""Read the Core world in the historical 2b8b218 diagnostic file from our own run."""
import base64
import gzip
import hashlib
import json
from pathlib import Path
import sys

source = json.loads(Path(sys.argv[1]).read_text())
payload = source["payloadJson"]
if source["formatVersion"] != 2 or hashlib.sha256(payload.encode()).hexdigest() != source["sha256"]:
    raise ValueError('Wrong envelope or corrupt diagnostic input')
session = json.loads(gzip.decompress(base64.b64decode(payload, validate=True)))
with Path(sys.argv[2]).open('xb') as f:
    f.write(gzip.compress(session['worldJson'].encode(), compresslevel=1, mtime=0))
