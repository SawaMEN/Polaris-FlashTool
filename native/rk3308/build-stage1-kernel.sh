#!/usr/bin/env bash
# SPDX-License-Identifier: MIT
# Compile-only RK3308 NAND/USB candidate; NO board DT or boot image package.
set -euo pipefail
export LC_ALL=C
test "$#" -eq 1
here="$(cd "$(dirname "$0")" && pwd)"
out="$(realpath -m "$1")"
mkdir -p "$out"
version=6.12.121
archive="linux-$version.tar.xz"
digest=7b2d2012e6ec4014dd5c4762100e110bc48ee03852ca687afde8a21e85d62608
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
curl --fail --location --retry 2 --proto '=https' --proto-redir '=https' \
  "https://cdn.kernel.org/pub/linux/kernel/v6.x/$archive" -o "$work/$archive"
printf '%s  %s\n' "$digest" "$work/$archive" | sha256sum -c -
tar -xJf "$work/$archive" -C "$work"
src="$work/linux-$version"
build="$work/build"
mkdir -p "$build"
export ARCH=arm64 CROSS_COMPILE=aarch64-linux-gnu-
export KBUILD_BUILD_USER=polaris KBUILD_BUILD_HOST=stage1
export KBUILD_BUILD_TIMESTAMP='Sun Dec 6 00:00:00 UTC 2026' KBUILD_BUILD_VERSION=1
python3 "$here/guard-stage1-nand.py" "$src"
make -C "$src" O="$build" KCONFIG_ALLCONFIG="$here/stage1.config" allnoconfig
make -C "$src" O="$build" olddefconfig
python3 "$here/check-stage1-config.py" "$build/.config"
make -C "$src" O="$build" -j"$(nproc)" Image
install -m 0644 "$build/arch/arm64/boot/Image" "$out/Image-rk3308-COMPILE-ONLY"
install -m 0644 "$build/.config" "$out/kernel.config"
make -s -C "$src" O="$build" kernelrelease > "$out/kernel-release.txt"
printf '%s  %s\n' "$digest" "$archive" > "$out/source-sha256.txt"
(cd "$out" && sha256sum Image-rk3308-COMPILE-ONLY kernel.config kernel-release.txt source-sha256.txt > kernel-SHA256SUMS)
# No board DT, boot packing or automated hardware execution.
