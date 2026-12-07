#!/usr/bin/env python3
"""Patch only reviewed anchors. Compile-only prototype; not a safety certification."""
import argparse
from pathlib import Path

def once(text, old, new):
    if text.count(old) != 1:
        raise ValueError("unexpected kernel source: " + old[:100])
    return text.replace(old, new, 1)

def guard(text):
    text = once(text, "chip->bbt_options = NAND_BBT_USE_FLASH | NAND_BBT_NO_OOB;",
                "/* POLARIS: RAM-only bad-block table. */\n\tchip->bbt_options = 0;")
    text = once(text, '\tif (!of_get_property(np, "reg", &nsels))',
                '\t/* Reject the DT override before nand_scan can use flash BBT. */\n'
                '\tif (of_property_read_bool(np, "nand-on-flash-bbt"))\n\t\treturn -EROFS;\n\n'
                '\tif (!of_get_property(np, "reg", &nsels))')
    text = once(text, "\tif (!check_only)\n\t\trk_nfc_select_chip(chip, op->cs);",
                """\tunsigned int i;

\t/* Reject program/erase commands before controller execution. */
\tfor (i = 0; i < op->ninstrs; i++) {
\t\tif (op->instrs[i].type != NAND_OP_CMD_INSTR)
\t\t\tcontinue;
\t\tswitch (op->instrs[i].ctx.cmd.opcode) {
\t\tcase NAND_CMD_SEQIN:
\t\tcase NAND_CMD_PAGEPROG:
\t\tcase NAND_CMD_CACHEDPROG:
\t\tcase NAND_CMD_RNDIN:
\t\tcase NAND_CMD_ERASE1:
\t\tcase NAND_CMD_ERASE2:
\t\t\treturn -EROFS;
\t\t}
\t}
\tif (!check_only)
\t\trk_nfc_select_chip(chip, op->cs);""")
    # Keep upstream implementations compiled but ensure callbacks cannot
    # issue DMA/program transfers, even if they ignore exec_op errors.
    text = once(text, "\tchip->ecc.write_page_raw = rk_nfc_write_page_raw;",
                "\tchip->ecc.write_page_raw = rk_nfc_write_page_raw;")
    for name in ("rk_nfc_write_page_raw", "rk_nfc_write_page_hwecc"):
        start = text.index("static int " + name + "(")
        body = text.index("{", start)
        # Preserve declaration placement and use an unconditional return
        # immediately before the first executable line of each function.
        anchor = ("\tpages_per_blk = mtd->erasesize / mtd->writesize;" if name.endswith("_raw")
                  else "\tnand_prog_page_begin_op(chip, page, 0, NULL, 0);")
        end = text.index("\n}", body)
        block = text[body:end]
        block = once(block, anchor, "\t/* POLARIS compile-only write guard. */\n\treturn -EROFS;\n\n" + anchor)
        text = text[:body] + block + text[end:]
    text = once(text, "\tret = mtd_device_register(mtd, NULL, 0);",
                "\t/* Do not expose a writable MTD master. */\n\tmtd->flags &= ~MTD_WRITEABLE;\n\tret = mtd_device_register(mtd, NULL, 0);")
    return text

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("source", type=Path)
    args = parser.parse_args()
    path = args.source / "drivers/mtd/nand/raw/rockchip-nand-controller.c"
    original = path.read_text()
    modified = guard(original)
    if modified == original:
        raise SystemExit("NAND guard did not apply")
    path.write_text(modified)
    print("Applied compile-only Rockchip NAND write/BBT guards. Hardware safety unverified.")

if __name__ == "__main__":
    main()
