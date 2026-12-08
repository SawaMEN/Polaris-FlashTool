#!/usr/bin/env python3
"""Offline verification only. No extraction to disk, USB, or firmware writes."""
import argparse
import hashlib
import json
from pathlib import Path
import zipfile

HERE = Path(__file__).resolve().parent

def load(name):
    return json.loads((HERE / name).read_text(encoding="utf-8"))

def digest(f):
    h = hashlib.sha256()
    for chunk in iter(lambda: f.read(1024 * 1024), b""):
        h.update(chunk)
    return h.hexdigest()

def verify(root):
    bad = 0
    files = load("source-inventory.json")["files"]
    for entry in files:
        p = root / entry["name"]
        if not p.is_file():
            print("MISSING", p.name)
            bad += 1
            continue
        with p.open("rb") as f:
            ok = p.stat().st_size == entry["bytes"] and digest(f) == entry["sha256"]
        print("OK" if ok else "MISMATCH", p.name)
        bad += not ok
    for name, manifest, entries in (
        ("PVCR-5004-service-components.zip", "oem-components.json", "files"),
        ("PVCR5004-offline-repair-candidates.zip", "offline-repair-manifest.json", "ranges"),
    ):
        p = root / name
        if not p.is_file():
            continue
        m = load(manifest)[entries]
        expected = m if isinstance(m, dict) else {
            e["file"]: {"size": e["bytes"], "sha256": e["replacement_sha256"]} for e in m
        }
        try:
            with zipfile.ZipFile(p) as z:
                for n, spec in expected.items():
                    info = z.getinfo(n)
                    with z.open(info) as f:
                        ok = info.file_size == spec["size"] and digest(f) == spec["sha256"]
                    print("OK" if ok else "MISMATCH", name + ":" + n)
                    bad += not ok
        except (OSError, KeyError, zipfile.BadZipFile) as e:
            print("INVALID ZIP", name, str(e))
            bad += 1
    print("Source files:", len(files), "errors:", bad)
    return int(bool(bad))

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path, help="private folder with the 16 original files")
    raise SystemExit(verify(parser.parse_args().folder))
