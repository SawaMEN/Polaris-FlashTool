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
# Validate the intentionally inactive research skeleton with upstream includes.
aarch64-linux-gnu-gcc -E -nostdinc -undef -D__DTS__ -x assembler-with-cpp \
  -I "$src/include" -I "$src/arch/arm64/boot/dts/rockchip" \
  "$here/pvcr5001-unqualified.dts" -o "$work/pvcr5001.dts"
dtc -I dts -O dtb -o "$work/pvcr5001.dtb" "$work/pvcr5001.dts"
for node in nand-controller@ff4b0000 usb@ff400000 usb@ff440000 usb@ff450000 mmc@ff480000 mmc@ff490000 serial@ff0a0000 serial@ff0b0000 serial@ff0c0000 serial@ff0d0000 serial@ff0e0000; do
  test "$(fdtget -t s "$work/pvcr5001.dtb" "/$node" status)" = disabled
done
# Keep only the offline evidence, never publish this unqualified DTB.
python3 "$here/inspect-boot-chain.py" --dtb "$work/pvcr5001.dtb" > "$out/board-skeleton-evidence.json"
# Optional local evidence, never present in public CI by default.
board_args=()
if [[ -n "${POLARIS_ORIGINAL_BOOT_ARCHIVE:-}" ]]; then
  board_args=(--original-archive "$POLARIS_ORIGINAL_BOOT_ARCHIVE")
fi
python3 "$here/compare-board-dt.py" --reference-dtb "$work/pvcr5001.dtb" "${board_args[@]}" > "$out/board-port-evidence.json"
# Compile and audit a separate inactive NAND/OTG migration candidate.
aarch64-linux-gnu-gcc -E -nostdinc -undef -D__DTS__ -x assembler-with-cpp \
  -I "$src/include" -I "$src/arch/arm64/boot/dts/rockchip" \
  "$here/pvcr5001-stage1-candidate.dts" -o "$work/pvcr5001-candidate.dts"
dtc -I dts -O dtb -o "$work/pvcr5001-candidate.dtb" "$work/pvcr5001-candidate.dts"
python3 "$here/audit-stage1-bindings.py" --dtb "$work/pvcr5001-candidate.dtb" \
  --kernel-source "$src" "${board_args[@]}" > "$out/board-bindings-evidence.json"
cat "$out/board-bindings-evidence.json"
aarch64-linux-gnu-gcc -E -nostdinc -undef -D__DTS__ -x assembler-with-cpp \
  -I "$src/include" -I "$src/arch/arm64/boot/dts/rockchip" \
  "$here/pvcr5004-stage1-candidate.dts" -o "$work/pvcr5004-candidate.dts"
dtc -I dts -O dtb -o "$work/pvcr5004-candidate.dtb" "$work/pvcr5004-candidate.dts"
board5004_args=()
if [[ -n "${POLARIS_PVCR5004_DUMP:-}" ]]; then
  board5004_args=(--pvcr5004-dump "$POLARIS_PVCR5004_DUMP")
fi
python3 "$here/audit-stage1-bindings.py" --model 5004 --dtb "$work/pvcr5004-candidate.dtb" \
  --kernel-source "$src" "${board5004_args[@]}" > "$out/board-5004-bindings-evidence.json"
cat "$out/board-5004-bindings-evidence.json"
python3 "$here/audit-stage1-memory.py" "${board_args[@]}" > "$out/board-memory-evidence.json"
cat "$out/board-memory-evidence.json"
if ((${#board5004_args[@]})); then
  python3 "$here/audit-stage1-memory.py" "${board5004_args[@]}" > "$out/board-5004-memory-evidence.json"
  cat "$out/board-5004-memory-evidence.json"
fi
make -C "$src" O="$build" -j"$(nproc)" Image
install -m 0644 "$build/arch/arm64/boot/Image" "$out/Image-rk3308-COMPILE-ONLY"
python3 "$here/audit-stage1-ddr.py" --image "$out/Image-rk3308-COMPILE-ONLY" > "$out/board-ddr-image-evidence.json"
cat "$out/board-ddr-image-evidence.json"
install -m 0644 "$build/.config" "$out/kernel.config"
make -s -C "$src" O="$build" kernelrelease > "$out/kernel-release.txt"
printf '%s  %s\n' "$digest" "$archive" > "$out/source-sha256.txt"
(cd "$out" && sha256sum Image-rk3308-COMPILE-ONLY kernel.config kernel-release.txt source-sha256.txt > kernel-SHA256SUMS)
# No board DT, boot packing or automated hardware execution.
