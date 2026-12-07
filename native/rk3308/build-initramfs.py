#!/usr/bin/env python3
"""Build a deterministic Linux newc initramfs, no privileged mknod required."""
import argparse
import gzip
import hashlib
import json
import os
from pathlib import Path
import stat
import struct
import tempfile

MAX_ELF = 8 * 1024 * 1024

def sha(data):
    return hashlib.sha256(data).hexdigest()

def static_arm64(data):
    # ELF64 little-endian ET_EXEC or ET_DYN, AArch64, no PT_INTERP.
    if len(data) < 64 or len(data) > MAX_ELF or data[:6] != b'\x7fELF\x02\x01':
        raise ValueError("not a bounded ELF64 LE executable")
    typ, machine = struct.unpack_from('<HH', data, 16)
    phoff = struct.unpack_from('<Q', data, 32)[0]
    entsize, count = struct.unpack_from('<HH', data, 54)
    if typ not in (2, 3) or machine != 183 or entsize != 56 or not 1 <= count <= 128:
        raise ValueError("not an AArch64 executable")
    if phoff < 64 or phoff + entsize * count > len(data):
        raise ValueError("invalid ELF program table")
    types = [struct.unpack_from('<I', data, phoff + n * entsize)[0] for n in range(count)]
    if 3 in types or 1 not in types:
        raise ValueError("dynamic interpreter or no PT_LOAD")

def pad(buf):
    buf.extend(b'\0' * (-len(buf) % 4))

def archive(entries):
    buf = bytearray()
    for ino, (name, mode, data, major, minor) in enumerate(entries + [('TRAILER!!!', 0, b'', 0, 0)], 1):
        key = name.encode('ascii') + b'\0'
        fields = (ino, mode, 0, 0, 2 if stat.S_ISDIR(mode) else 1, 0, len(data),
                  0, 0, major, minor, len(key), 0)
        buf.extend(b'070701' + ''.join(f'{v:08x}' for v in fields).encode('ascii'))
        buf.extend(key)
        pad(buf)
        buf.extend(data)
        pad(buf)
    return bytes(buf)

def entries(init, agent, cdc=None):
    result = [
        ('.', stat.S_IFDIR | 0o755, b'', 0, 0),
        ('bin', stat.S_IFDIR | 0o755, b'', 0, 0),
        ('dev', stat.S_IFDIR | 0o755, b'', 0, 0),
        ('dev/console', stat.S_IFCHR | 0o600, b'', 5, 1),
        ('dev/null', stat.S_IFCHR | 0o666, b'', 1, 3),
        ('init', stat.S_IFREG | 0o555, init, 0, 0),
        ('bin/mtd-probe', stat.S_IFREG | 0o555, agent, 0, 0),
    ]
    if cdc is not None:
        result.append(('bin/cdc-gadget', stat.S_IFREG | 0o555, cdc, 0, 0))
    return result

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--init', required=True, type=Path)
    parser.add_argument('--agent', required=True, type=Path)
    parser.add_argument('--out', required=True, type=Path)
    parser.add_argument('--cdc', type=Path, help='include inactive research helper; PID 1 remains unchanged')
    args = parser.parse_args()
    init, agent = args.init.read_bytes(), args.agent.read_bytes()
    cdc = args.cdc.read_bytes() if args.cdc else None
    for binary in (init, agent) + ((cdc,) if cdc is not None else ()):
        static_arm64(binary)
    items = entries(init, agent, cdc)
    raw = archive(items)
    packed = gzip.compress(raw, compresslevel=9, mtime=0)
    # gzip OS header byte may vary by Python/zlib; use a fixed portable value.
    packed = packed[:9] + b'\xff' + packed[10:]
    if gzip.decompress(packed) != raw:
        raise RuntimeError("archive round-trip mismatch")
    args.out.mkdir(parents=True, exist_ok=True)
    metadata = {
        'schema': 1, 'state': 'ram-rootfs-only-not-maskrom-loader',
        'architecture': 'aarch64', 'storage_probe': False,
        'kernel_included': False, 'board_dtb_included': False,
        'init_sha256': sha(init), 'agent_sha256': sha(agent),
        'initramfs_sha256': sha(packed), 'initramfs_bytes': len(packed),
        'entries': [x[0] for x in items],
        'cdc_included': cdc is not None, 'cdc_autostart': False,
        'cdc_sha256': sha(cdc) if cdc is not None else None,
    }
    for name, data in [('initramfs.cpio.gz', packed),
                       ('initramfs.json', (json.dumps(metadata, indent=2) + '\n').encode())]:
        with tempfile.NamedTemporaryFile(dir=args.out, delete=False) as temp:
            temp.write(data)
            temp.flush()
            os.fsync(temp.fileno())
        os.replace(temp.name, args.out / name)
    print(json.dumps(metadata, indent=2))

if __name__ == '__main__':
    main()
