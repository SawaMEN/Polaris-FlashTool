# RK3308 DDR loader diagnostic evidence

All four CI jobs for 02362ec passed. Direct inspection of the three checked-in BOOT containers at that commit found the following 471 components (file offset 330 in each):

| Loader | 471 bytes | Diagnostic version after continuous RC4 |
|---|---:|---|
| 2022 DDR589 | 18432 | DDR Version V2.06 20211109 |
| 2019 | 12288 | DDR Version V1.26 |
| v2.11.143 | 18432 | DDR 32af251cc3 ... fwver: v2.11 |

All three contain the nearby strings LPDDR2, DDR3, Col=, Bank=, Row=, Size= and MB in the continuous RC4 view. The raw and sector-reset RC4 views did not expose this diagnostic cluster. V2.06 and V2.11 also contain training errors and capacity-detection failure strings, and reject RK3308A in favor of a v1.xx DDR binary. These are capabilities of code, not actual robot measurements. The checked-in loaders are candidates and not proven original PVCR 5001 DDR firmware. No device action or modified loader output.

New inspect-ddr-diagnostics.py checks container hashes and CRC using the existing catalog parser, then scans the 471 and FlashData components for diagnostic clusters with bounded output. Optional --uart-log FILE parses a single complete candidate geometry line and rejects failed or conflicting evidence. Its exact line format and bank semantics still need physical verification; the parser is intentionally conservative. Optional --sys-reg2/--sys-reg3 cross-check the DDR register decoder. No RAM address plan or hardware authorization is produced, even for matching data.

The next useful evidence is a real UART DDR initialization transcript from a known board or PPB1 register sample after board-specific validation. A transcript alone cannot prove the full DRAM bank map or BL31 runtime reservations. Do not infer capacity from firmware strings or select a loader on that basis.
