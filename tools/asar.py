"""Read-only access to Electron .asar archives (used to find vendor device pictures).

  python asar.py list <archive.asar> [regex]
  python asar.py get  <archive.asar> <inner/path> <out file>
"""
import json
import re
import struct
import sys


def header(path):
    with open(path, "rb") as f:
        _, hsize, _, jsize = struct.unpack("<4I", f.read(16))
        h = json.loads(f.read(jsize).decode("utf-8"))
    return h, 8 + hsize


def walk(node, prefix=""):
    for name, item in node.get("files", {}).items():
        p = f"{prefix}/{name}" if prefix else name
        if "files" in item:
            yield from walk(item, p)
        else:
            yield p, item


def get(path, inner):
    h, base = header(path)
    node = h
    for part in inner.split("/"):
        node = node["files"][part]
    if node.get("unpacked"):
        with open(path + ".unpacked/" + inner, "rb") as f:
            return f.read()
    with open(path, "rb") as f:
        f.seek(base + int(node["offset"]))
        return f.read(node["size"])


if __name__ == "__main__":
    cmd, arch = sys.argv[1], sys.argv[2]
    if cmd == "list":
        pat = re.compile(sys.argv[3], re.I) if len(sys.argv) > 3 else None
        h, _ = header(arch)
        for p, item in walk(h):
            if not pat or pat.search(p):
                print(item.get("size", 0), p)
    else:
        data = get(arch, sys.argv[3])
        open(sys.argv[4], "wb").write(data)
        print(len(data), "bytes")
