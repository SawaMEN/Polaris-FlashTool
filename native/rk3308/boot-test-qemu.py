#!/usr/bin/env python3
"""Optional full-kernel boot smoke test on QEMU virt, NEVER on a robot."""
import argparse
import subprocess
import sys
import time
from pathlib import Path

def main():
    p = argparse.ArgumentParser()
    p.add_argument('--kernel', required=True, type=Path)
    p.add_argument('--config', required=True, type=Path)
    p.add_argument('--initramfs', required=True, type=Path)
    p.add_argument('--log', required=True, type=Path)
    args = p.parse_args()
    gate = Path(__file__).with_name('check-boot-config.py')
    subprocess.run([sys.executable, str(gate), str(args.config)], check=True)
    if not args.kernel.is_file() or not args.initramfs.is_file():
        raise SystemExit('Missing kernel or initramfs')
    command = ['qemu-system-aarch64', '-machine', 'virt', '-cpu', 'cortex-a53',
               '-m', '256M', '-smp', '1', '-nodefaults', '-display', 'none',
               '-monitor', 'none', '-serial', 'stdio', '-nic', 'none',
               '-no-reboot', '-kernel', str(args.kernel),
               '-initrd', str(args.initramfs),
               '-append', 'console=ttyAMA0 rdinit=/init panic=-1']
    args.log.parent.mkdir(parents=True, exist_ok=True)
    with args.log.open('wb') as log:
        proc = subprocess.Popen(command, stdout=log, stderr=subprocess.STDOUT)
        try:
            deadline = time.monotonic() + 120
            while time.monotonic() < deadline:
                if args.log.stat().st_size > 8 * 1024 * 1024:
                    raise SystemExit('QEMU log limit exceeded')
                data = args.log.read_bytes()
                if b'POLARIS_RAM_FAILED_V1' in data or b'Kernel panic' in data:
                    raise SystemExit('RAM boot failed; inspect log')
                if b'POLARIS_RAM_READY_V1' in data and b'POLARIS_RAM_INIT v1' in data:
                    if proc.poll() is not None:
                        raise SystemExit('QEMU exited during boot')
                    print('QEMU RAM-only init and agent self-test passed')
                    return
                if proc.poll() is not None:
                    raise SystemExit('QEMU exited before readiness')
                time.sleep(0.25)
            raise SystemExit('QEMU readiness timeout')
        finally:
            proc.terminate()
            try:
                proc.wait(timeout=5)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.wait()

if __name__ == '__main__':
    main()
