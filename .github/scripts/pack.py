#!/usr/bin/env python3
import gzip
import io
import json
import os
import sys
import tarfile

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SHIPPED = ["package.json", "README.md", "CHANGELOG.md", "LICENSE.md", "Editor", "Runtime", "Samples~"]
FIXED_TIME = 1767225600


def shipped_paths():
    for top in SHIPPED:
        full = os.path.join(ROOT, top)
        if not os.path.exists(full):
            sys.exit("missing " + top)
        yield top
        if needs_meta(top):
            yield top + ".meta"
        for folder, dirs, files in os.walk(full):
            dirs[:] = [d for d in dirs if not d.startswith(".")]
            for name in dirs + [f for f in files if not f.startswith(".")]:
                yield os.path.relpath(os.path.join(folder, name), ROOT).replace(os.sep, "/")


def needs_meta(path):
    return not path.endswith(".meta") and not any(part.endswith("~") for part in path.split("/"))


def main():
    if len(sys.argv) != 2:
        sys.exit("usage: pack.py <output.tgz>")
    paths = sorted(set(shipped_paths()))
    present = set(p for p in paths if os.path.exists(os.path.join(ROOT, p)))
    missing = [p for p in paths if p not in present] + [p for p in paths if needs_meta(p) and p + ".meta" not in present]
    if missing:
        sys.exit("no .meta file for: " + " ".join(sorted(set(m[:-5] if m.endswith(".meta") else m for m in missing))))
    buffer = io.BytesIO()
    with tarfile.open(fileobj=buffer, mode="w", format=tarfile.USTAR_FORMAT) as tar:
        for path in paths:
            full = os.path.join(ROOT, path)
            info = tarfile.TarInfo("package/" + path)
            info.mtime = FIXED_TIME
            info.uid = info.gid = 0
            info.uname = info.gname = "root"
            if os.path.isdir(full):
                info.type = tarfile.DIRTYPE
                info.mode = 0o755
                tar.addfile(info)
            else:
                with open(full, "rb") as handle:
                    data = handle.read()
                info.size = len(data)
                info.mode = 0o644
                tar.addfile(info, io.BytesIO(data))
    output = os.path.abspath(sys.argv[1])
    os.makedirs(os.path.dirname(output), exist_ok=True)
    with open(output, "wb") as handle:
        with gzip.GzipFile(filename="", mode="wb", fileobj=handle, mtime=0) as archive:
            archive.write(buffer.getvalue())
    with open(os.path.join(ROOT, "package.json")) as handle:
        version = json.load(handle)["version"]
    print(output + " " + version)


main()
