#!/usr/bin/env python3
"""Conservative first-boot kernel config gate. Does not certify board boot."""
import argparse
from pathlib import Path

REQUIRED = ('ARM64', 'BLK_DEV_INITRD', 'RD_GZIP', 'BINFMT_ELF', 'PRINTK',
            'TTY', 'SERIAL_AMBA_PL011', 'SERIAL_AMBA_PL011_CONSOLE')
# Deliberately omit storage from stage 0, including built-in drivers.
DISABLED = ('MTD', 'MMC', 'BLOCK', 'SCSI', 'ATA', 'USB_STORAGE', 'UBIFS_FS',
            'MODULES', 'DEVTMPFS_MOUNT', 'CMDLINE_FORCE', 'BOOT_CONFIG')

def audit(text):
    cfg = {}
    for line in text.splitlines():
        if line.startswith('CONFIG_') and '=' in line:
            key, value = line[7:].split('=', 1)
            if key in cfg:
                raise ValueError('duplicate config: ' + key)
            cfg[key] = value
        elif line.startswith('# CONFIG_') and line.endswith(' is not set'):
            key = line[9:-11]
            if key in cfg:
                raise ValueError('duplicate config: ' + key)
            cfg[key] = 'n'
    errors = [name + ' must be y' for name in REQUIRED if cfg.get(name) != 'y']
    errors += [name + ' must be absent/n' for name in DISABLED if cfg.get(name, 'n') != 'n']
    if cfg.get('CMDLINE', '""') not in ('""', ''):
        errors.append('built-in command line must be empty')
    if cfg.get('INITRAMFS_SOURCE', '""') not in ('""', ''):
        errors.append('built-in initramfs must be empty')
    return errors

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('config', type=Path, nargs='?')
    parser.add_argument('--self-test', action='store_true')
    args = parser.parse_args()
    if args.self_test:
        good = '\n'.join('CONFIG_' + name + '=y' for name in REQUIRED)
        good += '\n' + '\n'.join('# CONFIG_' + name + ' is not set' for name in DISABLED)
        assert not audit(good)
        assert audit(good.replace('# CONFIG_MTD is not set', 'CONFIG_MTD=y'))
        assert audit(good.replace('CONFIG_ARM64=y', 'CONFIG_ARM64=n'))
        assert audit(good + '\nCONFIG_CMDLINE="root=/dev/mtdblock0"')
        print('stage0 config self-test OK')
        return
    if not args.config:
        parser.error('config required')
    errors = audit(args.config.read_text())
    if errors:
        raise SystemExit('\n'.join(errors))
    print('Stage0 config gate passed; not a hardware safety certification.')

if __name__ == '__main__':
    main()
