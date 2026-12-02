"""Find UTF-16 and ASCII strings in VelocityX.dll that mention layouts / LED maps."""
import re
import sys

data = open(sys.argv[1], "rb").read()
pat = re.compile(sys.argv[2], re.I)
seen = set()
for m in re.finditer(rb"(?:[\x20-\x7e]\x00){6,}", data):
    s = m.group().decode("utf-16le")
    if pat.search(s) and s not in seen:
        seen.add(s)
        print("U", hex(m.start()), s[:300])
for m in re.finditer(rb"[\x20-\x7e]{8,}", data):
    s = m.group().decode()
    if pat.search(s) and s not in seen:
        seen.add(s)
        print("A", hex(m.start()), s[:300])
