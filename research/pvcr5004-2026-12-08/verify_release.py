#!/usr/bin/env python3
"""Check all six local release parts and the combined archive hash without extracting."""
import argparse
import hashlib
import json
from pathlib import Path

def verify(folder):
    spec = json.loads(Path(__file__).with_name("release-parts.json").read_text(encoding="utf-8"))
    combined = hashlib.sha256()
    total = 0
    for part in spec["parts"]:
        path = folder / part["name"]
        if not path.is_file() or path.stat().st_size != part["bytes"]:
            print("MISSING OR INVALID LENGTH:", path.name)
            return 1
        h = hashlib.sha256()
        with path.open("rb") as f:
            for data in iter(lambda: f.read(1024 * 1024), b""):
                h.update(data)
                combined.update(data)
                total += len(data)
        if h.hexdigest() != part["sha256"]:
            print("SHA256 MISMATCH:", path.name)
            return 1
        print("OK:", path.name)
    if total != spec["archive_bytes"] or combined.hexdigest() != spec["archive_sha256"]:
        print("COMBINED SHA256 OR SIZE MISMATCH")
        return 1
    print("ALL SIX PARTS VERIFIED; combined SHA256:", combined.hexdigest())
    return 0

if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("folder", type=Path)
    raise SystemExit(verify(p.parse_args().folder))
