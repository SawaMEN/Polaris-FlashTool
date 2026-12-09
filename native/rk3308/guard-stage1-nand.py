#!/usr/bin/env python3
"""Patch only reviewed anchors. Compile-only prototype; not a safety certification."""
import argparse
from pathlib import Path

def once(text, old, new):
    if text.count(old) != 1:
        raise ValueError("unexpected kernel source: " + old[:100])
    return text.replace(old, new, 1)

def reject_write_callback(text, name):
    head = "static int " + name + "("
    if text.count(head) != 1:
        raise ValueError("unexpected kernel write callback: " + name)
    start = text.index("\n{", text.index(head))
    end = text.index("\n}", start)
    return text[:start] + "\n{\n\treturn -EROFS;" + text[end:]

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
    # Reject page and OOB writes at their entry points before any DMA or data
    # is submitted, even if the NAND core bypasses the MTD master flags.
    for kind in ("page_raw", "page_hwecc", "oob"):
        text = reject_write_callback(text, "rk_nfc_write_" + kind)
    text = once(text, "\t/* Disable flash wp. */\n\twritel(FMCTL_WP, nfc->regs + NFC_FMCTL);",
                "\t/* Keep NAND write protection asserted. */\n\twritel(0, nfc->regs + NFC_FMCTL);")
    for anchor in ("\t\tval &= ~FMCTL_CE_SEL_M;", "\n\tval &= ~FMCTL_CE_SEL_M;"):
        text = once(text, anchor, anchor.replace("~FMCTL_CE_SEL_M", "~(FMCTL_CE_SEL_M | FMCTL_WP)"))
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
