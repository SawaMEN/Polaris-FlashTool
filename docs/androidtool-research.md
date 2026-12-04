# AndroidTool / FWFactoryTool static research

User-provided files examined without executing them, 2026-12-04.

- AndroidTool.exe SHA256 682fa565c6eb5ebe1a451ddbf25bfeb053088479fe588569998dc53ba41041bf. UTF-16 strings include RKU_ReadComData, ComLog.txt, RKU_TestBadBlock, BuildBlockStateMap, ExportNoIDBData, RKU_ReadSector, RKU_ReadStorageList.
- FWFactoryTool.exe SHA256 347b8cc4197188be9c615fe91833ab55a64033f1136f9b422cb115e89e7c14a0. UTF-16 strings include bin\mkbootimg.exe, bin\unBootImg.exe, bin\AFPTool.exe, bin\RKImageMaker.exe and package-file. These dependencies were not supplied.

The existing repository upgrade_tool.exe includes "ReadComLog: RCL <File>" and "Reading com Log ok,save at %s". Implemented guarded local export with explicit success marker, file size cap, SHA256 and no overwrite, with device identity checked before and after. Available after USB plug/Loader enumeration even if the LBA probe fails. No new external EXE bundled.

Capability bit layout verified against https://github.com/xboot/xrock/blob/main/main.c . Observed 33 0E means Direct LBA, Vendor Storage, New Vendor Storage, Read Com Log, Switch Storage, LBA Parity, Read OTP Chip. Contrary to the vendor text output, Read IDB Config and Read Secure Mode bits are NOT set. Treat decoded bits as hints, not successful operations.

Added two-pass logical boot-area export (up to 4 MiB) via the existing verified read transport, with identity, hash and padding checks. Does not claim physical IDB/OOB. Bad-block mapping is not implemented: opcode 0x03 is documented but controller-specific response geometry and interpretation need verification. Do not infer physical block count from logical capacity or blindly switch storage, read OTP secrets, or send experimental commands. Future work: native bad-block protocol, physical IDB, storage enumeration, RKGPT/ENV, Android Boot Image parser, package editing.

References: https://github.com/rockchip-linux/rkdeveloptool/blob/master/RKComm.h ; https://github.com/linux-rockchip/rkflashtool/blob/master/doc/protocol.txt ; https://github.com/vicharak-in/Linux_Upgrade_Tool/blob/master/README.md .
