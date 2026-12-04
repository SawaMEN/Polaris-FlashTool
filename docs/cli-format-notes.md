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
