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
# Generate only upstream USB images in the temporary workspace. Never export them.
ddr="$rkbin/bin/rk33/rk3308_ddr_589MHz_uart2_m1_v2.11.bin"
bl31="$rkbin/bin/rk33/rk3308_bl31_v2.28.elf"
make -C "$src" O="$build" -j"$(nproc)" u-boot.bin u-boot.dtb spl/u-boot-spl.bin tools
test -s "$build/u-boot.dtb"
package="$work/usb-reference"
mkdir -p "$package"
mapfile -t dtbs < <(find "$build" -name rk3308-rock-pi-s.dtb -type f)
test "${#dtbs[@]}" -ge 1
dt_dir="$(dirname "$(dirname "${dtbs[0]}")")"
spl_dtb="$(sed -n 's/^CONFIG_SPL_OF_REAL=//p' "$build/.config")"
spl_pad=1
if grep -qx CONFIG_SPL_SEPARATE_BSS=y "$build/.config"; then spl_pad=""; fi
(
cd "$build"
"$src/tools/binman/binman" --toolpath "$build/tools" build -u -m \
    -d "$build/u-boot.dtb" -O "$package" -I "$build" -I "$src" -I "$dt_dir" \
    -i simple-bin-usb471 -i simple-bin-usb472 \
    -a of-list=rockchip/rk3308-rock-pi-s -a default-dt=rockchip/rk3308-rock-pi-s \
    -a rockchip-tpl-path="$ddr" -a atf-bl31-path="$bl31" \
    -a spl-dtb="$spl_dtb" -a spl-bss-pad="$spl_pad"
)
python3 "$here/audit-usb-reference.py" \
    --usb471 "$package/u-boot-rockchip-usb471.bin" --usb472 "$package/u-boot-rockchip-usb472.bin" \
    --ddr "$ddr" --bl31 "$bl31" --uboot "$build/u-boot-nodtb.bin" --config "$build/.config" \
    > "$out/usb-reference-evidence.json"
cat "$out/usb-reference-evidence.json"
python3 "$here/inspect-ddr-handoff.py" --catalog "$here/../../loaders" --rkbin "$rkbin" \
    --usb471 "$package/u-boot-rockchip-usb471.bin" > "$out/ddr-handoff-evidence.json"
python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); print("DDR provenance:",[(x["loader"],x["state"],x.get("pinned_ddr_matches",[])) for x in d["loaders"]])' "$out/ddr-handoff-evidence.json"


# Test the read-only EP0 codec on host and AArch64 before the halt-only build.
gcc -std=c17 -O2 -Wall -Wextra -Werror "$here/test-preboot-usb-reference.c" -o "$work/preboot-host"
"$work/preboot-host" > "$work/preboot-host.bin"
aarch64-linux-gnu-gcc -std=c17 -O2 -Wall -Wextra -Werror -static "$here/test-preboot-usb-reference.c" -o "$work/preboot-arm64"
qemu-aarch64 "$work/preboot-arm64" > "$work/preboot-arm64.bin"
cmp "$work/preboot-host.bin" "$work/preboot-arm64.bin"
python3 "$here/preboot-usb-reference.py" --self-test "$work/preboot-host.bin"
# Separate halt-only diagnostic ELF. Build after all reference package checks.
# Do not repack the diagnostic ELF, publish it, or reuse the reference USB files.
python3 "$here/preboot-spl-reference.py" --self-test
python3 "$here/preboot-spl-reference.py" --patch-source "$src"
make -C "$src" O="$build" -j"$(nproc)" spl/u-boot-spl
aarch64-linux-gnu-nm "$build/spl/u-boot-spl" > "$work/preboot-symbols.txt"
grep -Eq ' [Tt] polaris_preboot_report$' "$work/preboot-symbols.txt"
aarch64-linux-gnu-objdump -d --disassemble=polaris_preboot_report "$build/spl/u-boot-spl" > "$out/preboot-disassembly.txt"
grep -qi 'mrs.*currentel' "$out/preboot-disassembly.txt"
grep -qi 'mrs.*cntfrq_el0' "$out/preboot-disassembly.txt"
aarch64-linux-gnu-readelf -h "$build/spl/u-boot-spl" > "$out/preboot-elf-header.txt"
sha256sum "$build/spl/u-boot-spl" | sed "s|$build/||" > "$out/preboot-elf-SHA256SUMS"
git -C "$src" diff > "$out/preboot-source.patch"
printf '%s\n' 'Halt-only reference ELF compiled; no hardware execution or boot authority.' > "$out/preboot-status.txt"


# Separate peripheral-driver SPL configuration, after halt-only UART audit.
# No assigned USB identity, no binary packaging or transfer.
gcc -std=c17 -O2 -Wall -Wextra -Werror "$here/test-preboot-ep0-reference.c" -o "$work/ep0-host"
"$work/ep0-host"
aarch64-linux-gnu-gcc -std=c17 -O2 -Wall -Wextra -Werror -static "$here/test-preboot-ep0-reference.c" -o "$work/ep0-arm64"
qemu-aarch64 "$work/ep0-arm64"
usbbuild="$work/usb-build"
python3 "$here/audit-dwc2-spl-reference.py" --patch-source "$src"
make -C "$src" O="$usbbuild" rock-pi-s-rk3308_defconfig
"$src/scripts/kconfig/merge_config.sh" -m -O "$usbbuild" "$usbbuild/.config" "$here/spl-reference.config" "$here/dwc2-spl-reference.config"
make -C "$src" O="$usbbuild" olddefconfig
python3 "$here/audit-dwc2-spl-reference.py" --config "$usbbuild/.config"
make -C "$src" O="$usbbuild" -j"$(nproc)" spl/u-boot-spl
test -s "$usbbuild/spl/u-boot-spl.dtb"
aarch64-linux-gnu-nm "$usbbuild/spl/u-boot-spl" > "$work/dwc2-symbols.txt"
python3 "$here/audit-dwc2-spl-reference.py" --config "$usbbuild/.config" --symbols "$work/dwc2-symbols.txt" \
    --dtb "$usbbuild/spl/u-boot-spl.dtb" > "$out/dwc2-spl-evidence.json"
install -m 0644 "$usbbuild/.config" "$out/dwc2-reference.config"
git -C "$src" diff > "$out/dwc2-source.patch"
aarch64-linux-gnu-readelf -h "$usbbuild/spl/u-boot-spl" > "$out/dwc2-elf-header.txt"
aarch64-linux-gnu-objdump -d --disassemble=board_init_r "$usbbuild/spl/u-boot-spl" > "$out/dwc2-board-init.txt"
grep -Eq 'bl[[:space:]].*<polaris_preboot_report>' "$out/dwc2-board-init.txt"
grep -Eq 'bl[[:space:]].*<hang>' "$out/dwc2-board-init.txt"
cat "$out/dwc2-spl-evidence.json"

# Standalone PVCR5001 topology candidate against the pinned U-Boot DT source.
# This is not the reference board's active DT and is never passed to binman.
aarch64-linux-gnu-gcc -E -x assembler-with-cpp -nostdinc -undef -D__DTS__ \
    -I "$here" -I "$src/dts/upstream/src/arm64/rockchip" -I "$src/dts/upstream/include" \
    -I "$src/include" "$here/pvcr5001-spl-reference.dts" -o "$work/pvcr5001-spl.dts"
dtc -I dts -O dtb -o "$work/pvcr5001-spl.dtb" "$work/pvcr5001-spl.dts"
original_args=()
if [[ -n "${POLARIS_ORIGINAL_BOOT_ARCHIVE:-}" ]]; then
    original_args=(--original-archive "$POLARIS_ORIGINAL_BOOT_ARCHIVE")
fi
python3 "$here/audit-pvcr5001-spl-reference.py" --dtb "$work/pvcr5001-spl.dtb" \
    --reference-elf "$usbbuild/spl/u-boot-spl" "${original_args[@]}" > "$out/pvcr5001-spl-evidence.json"
cat "$out/pvcr5001-spl-evidence.json"

# Inspect the actual reference linker footprint and fixed PPB1 DMA BSS object.
python3 "$here/audit-spl-placement.py" --self-test
aarch64-linux-gnu-nm -n -S --defined-only "$usbbuild/spl/u-boot-spl" > "$work/dwc2-sized-symbols.txt"
placement_args=(--elf "$usbbuild/spl/u-boot-spl"
    --symbols "$work/dwc2-sized-symbols.txt" --config "$usbbuild/.config"
    --dtb "$usbbuild/spl/u-boot-spl.dtb"
    --gd-offsets "$usbbuild/include/generated/generic-asm-offsets.h")
python3 "$here/audit-spl-placement.py" "${placement_args[@]}" "${original_args[@]}" > "$out/spl-placement-evidence.json"
cat "$out/spl-placement-evidence.json"
if [[ -n "${POLARIS_PVCR5004_DUMP:-}" ]]; then
    python3 "$here/audit-spl-placement.py" "${placement_args[@]}" --pvcr5004-dump "$POLARIS_PVCR5004_DUMP" \
        > "$out/pvcr5004-spl-placement-evidence.json"
    cat "$out/pvcr5004-spl-placement-evidence.json"
fi

# Extract diagnostic strings from hash/CRC-checked vendor DDR stages, no execution.
python3 "$here/inspect-ddr-diagnostics.py" --self-test
python3 "$here/inspect-ddr-diagnostics.py" --catalog "$here/../../loaders" > "$out/ddr-diagnostics-evidence.json"
python3 -c 'import json,sys;d=json.load(open(sys.argv[1]));print("DDR diagnostic views:",[(x["loader"],[(p["stage"],p["diagnostic_views"]) for p in x.get("components",[])]) for x in d["loaders"]])' "$out/ddr-diagnostics-evidence.json"
