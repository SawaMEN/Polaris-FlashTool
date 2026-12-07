# Windows CLI compatibility (PVCR 5001)

Observed after RAM loader 2.11.143 on a user's device (2026-12-04): `Mode=Maskrom SerialNo=rockchip`, followed by successful rfi:

```text
Flash Info:
    Flash Size: 464MB,value=0xe8000
    Block Size: 256KB,value=512
    Page Size: 4KB,value=8
    LBA Size: 1
    ECC Bits: 16
    Access Time: 32
    Flash CS: <0>
```

The previous parser only recognized "Flash Size: 950272 Sectors". The exact vendor value is 950272 512-byte sectors = 486539264 bytes. The MB integer is a display value; never compute addresses from it alone.

Verified literal format strings in the repository's upgrade_tool.exe: Flash Size has a hexadecimal value, Flash ID uses 5 padded hexadecimal bytes, Capability uses 8 padded hexadecimal bytes, and Chip Info has a formatted string. Public logs from upgrade_tool and rkdeveloptool show the same field labels and occasionally unpadded hexadecimal bytes. Parsers now require exact lengths and reject contradictory or duplicate explicit capacities and ambiguous IDs.

Regression fixtures include the real rfi output above. FlashID, ChipInfo, Capability and actual data reading on this device still require confirmation. Do not treat successful rfi as proof of healthy NAND or authority to write. No automatic DB retry, no erase, no change to the write guard.

Reference: https://gist.github.com/warpme/4f45d0f80fe94f8e66c2e663091097ba (RCI/RCB output).

## PVCR 5001 capability (observed)

`Flash ID:98 DC 90 26 76`, `Chip Info: 38 30 33 33 FF FF FF FF FF FF FF FF FF FF FF FF`, `Capability:33 0E 00 00 00 00 00 00`. Direct LBA is set (bit 0). The additional first-4MiB and Read LBA flags are not set. A read-only trial is now permitted with explicit warnings; exact length, identity, repeated samples at LBA 0, LBA 8192 and the tail are checked. RecoveryPlan, write session and permanent-loader guards still require the strict flag set; MaskROM writes remain blocked. Logical capture does not prove complete physical NAND or correct boot-area mapping. No claim of successful actual reading until device results arrive.

References: https://sources.debian.org/src/rkdeveloptool/1.32%2Bgit20210408.46bb4c0-3/main.cpp and https://github.com/xboot/xrock/blob/main/main.c

## Observed 0xCC tail on PVCR 5001

User log: two successful, matching reads of 64 sectors at LBA 0 and 8192; distinct SHA256 between the two addresses. Both reads of 2048 sectors at LBA 0xE7800 returned 1 MiB of CC. This is a degraded read session, not a failed USB connection. Keep read-only diagnostics available, latch suspect memory and prohibit writes. Full dump validation remains strict. The 16 MiB logical map includes the earlier donor's 32 MiB boundary and detects mixed ranges with at least 1 MiB contiguous CC. Cause (loader mapping, transport, or NAND) remains unknown.

Boundary probe: eight paired 64-sector samples for the observed 464 MiB NAND, including addresses immediately before, at and after 32 MiB. Save raw A/B samples and CSV separately, stop on mismatch or transport failure; no write. Diagnostic report can analyze the beginning even when matching tail samples consist of CC.

## Read-only command optimization and comparison

CLI read-only sessions retain a confirmed Flash identity for up to eight ranges or 60 seconds; every range checks the same PnP node, LocationID and reported mode before and after transfer. Explicit identity checks remain fresh; write sessions keep full checks. NativeCapture flushes every 16 MiB and checks full identity every 64 MiB and at pass boundaries. No retries on a CLI error. New read-size comparison saves duplicate 1/8/64/128-sector samples at 4 MiB and around 32 MiB, comparing overlapping bytes. It does not repair the CC issue or authorize writes. Compare another catalog Loader only after a genuine cold MaskROM session; selecting a file does not replace a resident usbplug. WinUSB driver selection remains manual.

WinUSB comparison now recognizes an exact UTF-16 USB serial descriptor `rockchip` on a raw MaskROM descriptor as a read-only candidate. Bulk endpoints and full NativeFlashIdentity must be available; raw MaskROM remains non-writable and RAM download is rejected while this marker is present. No automatic driver switch. Descriptor parser has synthetic tests; real RK3308 validation still required.


## RAM Loader handoff to Rockusb usbplug

A successful RAM 471/472 transfer can re-enumerate Windows from libusb to Rockusb while the vendor CLI continues to report `Mode=Maskrom SerialNo=rockchip`. This is the expected usbplug state, not proof that the original cold MaskROM is still active. The app now treats a driver change as a continuation only when the RAM transfer was confirmed in the same operation and the new Rockusb state reports either Loader or the usbplug marker. It then verifies Flash identity and repeated read samples before recording the resident Loader/session association. No automatic `db` retry is performed.

This exception is limited to the experimental `wlx` workflow. Generic recovery remains restricted to ordinary Loader mode. Experimental writes additionally require the same-session RAM Loader, Rockusb, both `Read LBA` and `First 4 MiB Access` capability flags, and no latched 0xCC/suspect-memory condition. A read-capable usbplug without those flags remains read-only. The flags are necessary gates, not proof of NAND health or a complete backup.

## Automatic boundary check and explicit connection repair

Connection preparation repeats 64-sector reads immediately before and after LBA 65536 when capacity permits. Any CC sectors latch the suspect-memory guard; only matching nonuniform/non-CC data before the boundary and fully CC data after it trigger the RAM repair offer. A deliberate Connect action in automatic Loader mode invokes the existing consent-gated RAM repair flow once per observed USB connection; the background USB timer only reads. No driver change or RAM write occurs without the existing confirmation. After any attempted RAM patch (including uncertain status) or an already-expanded profile, short reconnect probes cannot clear the write lock for the lifetime of the process. Post-patch comparisons also require the prefix before 32 MiB to remain byte-identical. This is not a hardware validation or permission to flash.

## Automatic full capture after RAM repair

The consent-gated repair action now starts a full logical capture after the boundary check succeeds (including an already-expanded known profile). It keeps the same native USB handle and reads the entire address space twice; the second pass compares each range against disk and writes a CSV map with both hashes and the number of fully CC-filled sectors. Any mismatch, interrupted read, identity change or CC sector prevents publication as a verified backup. Available evidence remains in partial files. No third or fourth USB pass is needed. The default destination is the current user's Documents/PolarisFlashTool/Backups, with a unique capture directory and a free-space check. libusb capture manifests are supported. The RAM repair write lock stays active; a successful logical capture does not prove physical NAND/OOB or authorize writes.

## Bounded donor write pilot (PVCR 6001 → PVCR 5001)

The explicit expert action may issue one `wlx misc` command for the exact observed 5001 Flash identity, resident application-loaded 2.06.136 or 2.11.143 and corresponding observed capability bytes. The fixed GPT range is LBA 0x4000/0x100, entirely below the observed 32 MiB read boundary. The original 128 KiB and neighbor samples are read twice; the original is saved durably, donor hashes and live GPT/PPT checked, and explicit consent required. Identical images skip writing. After one write, compare two reads against the donor and both adjacent 64-sector samples. No retries, erase, reboot, RAM-patched process or other partition is allowed in this pilot. A verified misc does not prove write addressing above 32 MiB. Generic and all-eight-partition write guards remain unchanged.

## Explicit forced all-eight donor experiment

The new expert action permits the exact PVCR 5001 target with an application-loaded, validated DDR589 2.06.136 or 2.11.143 RAM Loader on Rockusb to attempt all eight PVCR 6001 `wlx` commands despite missing optional addressing flags and the observed CC read limitation. It is an explicit destructive exception, not generic write authority. It retains Direct LBA, exact target identity, live CRC-valid GPT and matching PPT, catalog hash and size checks, a stable saved 32 MiB prefix, final operator consent and the RAM-patch lock. Each verified source file is opened read-only and held across the CLI command; each completed command and its output is journaled. In forced mode the readback proceeds in bounded chunks split at LBA 65536: only an exact match is verified; an entirely CC-filled mismatching chunk above the boundary is reported as unavailable, not as success or a write failure. Other mismatches, transport/identity errors and cancellation stop the operation. Counts of command completions, full/partial/unverified partitions are distinguished. No automatic retry, erase or reboot. The ordinary and pilot actions retain their policies. This permits an attempt, not a guarantee of programming or boot compatibility.

## Task-first workspace

Eight permanent sidebar sections replace the two-level navigation hub. Overview contains current USB/transport/flash state and one preparation action; connection settings are separate; donor flashing is visible under Firmware. Regular backup defaults to Documents/PolarisFlashTool/Backups, with optional folder selection. The explicit prepare-and-flash action validates one device, requests Rockusb rebind if necessary, prefers DDR589 for a cold MaskROM session without modifying the persistent Loader preference, and uses the existing destructive confirmation after the strict target/layout/hash preflight. Unknown resident loaders are not overwritten automatically; the application requests a cold MaskROM entry. Rebind requires matching PnP instance. No automatic NAND write follows background USB polling.

## Automatic home connection and compact task categories

The overview is the only primary connection panel: auto-connect checkbox, automatic/manual driver dropdown, automatic/manual Loader, observed active driver and known resident Loader (unknown versions are labeled unknown). The USB timer keeps a supported working driver and may bind verified Rockusb once for a missing/unsupported driver per attachment; Windows elevation remains required. It prepares the selected model's RAM Loader on a fresh MaskROM, retaining consent for unverified candidates and no blind retry. Model is suggested only when the USB description exactly names a supported model; generic RK3308 IDs cannot identify it. Manual driver changes are applied explicitly; resident Loader changes require cold MaskROM. Connection does not automatically invoke RAM repair or flash writes. Multi-action categories show one selected action through a dropdown; existing guarded buttons perform the original operations.

## Unified workspace output and backup library

The backup page lists local captures from the default or an explicitly selected root (bounded to 1000 immediate subdirectories), distinguishes incomplete captures from manifests with unverified hashes, and verifies a selected capture without folder dialogs. Ordinary captures now use the same strict per-range CC verification map as post-repair capture; a failed metadata publication does not leave a final-looking image. Device report, logical map, boundary matrix and read comparison output use unique names in Documents/PolarisFlashTool/Reports. Firmware library operations target the selected library row rather than the connected robot model. None of these changes grants NAND write permission.

## Internal I/O efficiency and session lifecycle

Read-only Rockchip CLI range and repeated identity success output is suppressed, while errors, initial identity, operation journals and durable write output remain visible. Each CLI session reports measured aggregate bytes, range count, identity checks and duration on disposal; identity/mode/PnP checks are not relaxed. Transport selection and device preflight use lightweight PnP scans where detailed INF/provider data is not needed. Failed/disposed CLI adapter sessions refuse further commands, and concurrent calls are rejected. Backup comparison authenticates both images during one streaming comparison pass instead of two separate complete hash passes; invalid sizes, reparse points and SHA mismatches still reject results. The suspect-memory latch survives short reconnection probes until an observed detach (RAM repair lock remains for process lifetime).

## Bundled upgrade_tool donor command selection

The Windows log from 2026-12-07 confirmed that the embedded upgrade_tool.exe (not rkdeveloptool) does not advertise wlx. The donor workflow now detects exact WL usage (with or without SizeSec) before donor extraction and uses fixed GPT-validated LBAs and image lengths, keeping named WLX only if explicitly advertised. No write-command fallback or retry. Direct WL and native paths use repeated CRC-validated GPT before and after the operation instead of depending on ppt; named WLX retains PPT checks. The command selection never changes write authority, exact target checks, operator consent, backup, readback or abort policies. Save CLI help and journal actual engine. Hardware success remains untested.

## Original PVCR 5001 boot evidence via Rockusb

CLI diagnostic now reuses the already-read 32 MiB prefix, checks the exact target and CRC-valid primary/agreed GPT, and independently rereads all three bounded uboot/trust/boot partitions. Only exact repeat matches without CC sectors produce a separate boot-evidence ZIP with image hashes, optional recognized live Android/RSCE DTB and manifest. Auto diagnostic includes this ZIP in the local diagnostic archive. Unsupported boot format still preserves the verified logical images; a transport/verification failure aborts publication. No home/userdata, write, erase, reset or RAM modifications. Archive may contain device-specific configuration; review before sharing. Not a complete backup or recovery authorization.

## PVCR 5001 Loader selection and exact observed CLI profiles

The 2026-12-07 08:25 log shows the force wizard replaced a manual 2.11.143 selection with DDR589 2.06.136. This produced ChipInfo 38303333FFFFFFFFFFFFFFFFFFFFFF7F and Capability 2302000000000000 at the same observed FlashID/capacity. The wizard now honors the validated manual choice or normal automatic order (2.11.143 first when available), requires a cold handoff if the resident candidate differs, and never swaps candidates following a failed USB transfer. Explicit CLI pilot/forced experiments match complete loader-specific identity tuples: DDR589 2.06.136 with the observed 7F/2302 tuple, 2.11.143 with the previous FF/330E tuple. No masking arbitrary ChipInfo bits, no generic/native write authority change. Read-only boot evidence recognizes both exact tuples. All existing GPT, identity stability, backup, consent and no-retry gates remain. These tuples describe Loader responses and do not prove physical board identity or successful writing.

## Observed WL block alignment (PVCR 5001, 2026-12-07)

Real CLI log confirms uboot, trust and misc written and fully read back via 2.11.143, then WL boot 0x4100 rejected as not aligned with block size 0x200. Direct WL full-donor plan now prebuilds a hash-verified exact concatenation of misc+boot (0x4000 / 0x5000 sectors) before consent, checks all other start addresses, submits one grouped command and verifies both source ranges separately. No padding, GPT changes, hidden retries, automatic resume or reboot. Existing partial flash is not assumed safe to repeat; retain original prefix and operation.txt. Home starts aligned but its length is not block-aligned; exact length remains untested and no padding into backup GPT is permitted. Native and named WLX flows unchanged. Also recognize Capstone 4 ORR/MOVZ aliases for offline read-limit analysis.

Boundary logging now explains why strict detection may be false despite 64/64 CC sectors above 32 MiB (uniform pre-boundary sample). No RAM-patch gating is relaxed. CLI forced readback never counts an all-CC chunk as verified even when the donor itself is all CC; above the boundary repeat must agree, below it the operation stops.
