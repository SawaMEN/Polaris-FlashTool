#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Compile-only upstream reference; never produce or upload a MaskROM package.
set -euo pipefail
test "$#" -eq 2
rkbin="$(realpath "$2")"
here="$(cd "$(dirname "$0")" && pwd)"
out="$(realpath -m "$1")"
mkdir -p "$out"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
src="$work/u-boot"
build="$work/build"
revision=ece349ade2973e220f524ce59e59711cc919263f
git init -q "$src"
git -C "$src" remote add origin https://github.com/u-boot/u-boot.git
git -C "$src" fetch --depth=1 origin "$revision"
git -C "$src" checkout --detach FETCH_HEAD
test "$(git -C "$src" rev-parse HEAD)" = "$revision"
export ARCH=arm CROSS_COMPILE=aarch64-linux-gnu-
export LC_ALL=C SOURCE_DATE_EPOCH=1784505600
# Keep the reference board explicitly named. No invented Polaris pinmux.
make -C "$src" O="$build" rock-pi-s-rk3308_defconfig
"$src/scripts/kconfig/merge_config.sh" -m -O "$build" "$build/.config" "$here/spl-reference.config"
make -C "$src" O="$build" olddefconfig
python3 "$here/audit-spl-reference.py" --config "$build/.config" --patch-source "$src"
# ELF build only, no binman packaging and no DDR/BL31 blobs.
make -C "$src" O="$build" -j"$(nproc)" u-boot
make -C "$src" O="$build" -j"$(nproc)" spl/u-boot-spl
aarch64-linux-gnu-nm "$build/spl/u-boot-spl" > "$work/spl-symbols.txt"
aarch64-linux-gnu-readelf -h "$build/spl/u-boot-spl" > "$out/spl-elf-header.txt"
aarch64-linux-gnu-readelf -h "$build/u-boot" > "$out/uboot-elf-header.txt"
aarch64-linux-gnu-objdump -d --disassemble=board_boot_order "$build/spl/u-boot-spl" > "$out/spl-boot-order.txt"
python3 "$here/audit-spl-reference.py" --config "$build/.config" --symbols "$work/spl-symbols.txt" > "$out/audit.txt"
install -m 0644 "$build/.config" "$out/reference.config"
git -C "$src" diff > "$out/source.patch"
printf '%s\n' "$revision" > "$out/upstream-commit.txt"
sha256sum "$build/spl/u-boot-spl" "$build/u-boot" | sed "s|$build/||" > "$out/elf-SHA256SUMS"
python3 "$here/inspect-rkbin.py" --catalog "$here/../../loaders" --rkbin "$rkbin" \
    --elf spl "$build/spl/u-boot-spl" --elf u-boot "$build/u-boot" > "$out/boot-chain-evidence.json"
cat "$out/audit.txt"
cat "$out/boot-chain-evidence.json"
