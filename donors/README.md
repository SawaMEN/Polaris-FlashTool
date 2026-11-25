# Donor archive catalog (NOT recovery firmware)

PVCR-6001/catalog.json records the eight actual files provided by the maintainer, sizes, formats and SHA256. Original ZIP: PVCR-6001-blocks.zip, 145897161 bytes, SHA256 27f458f7a7b768c1af9c6485d61563ea04bc64be776086d437d13194c20c6a96. The binary archive is not committed; ordinary GitHub files are limited to 100 MiB and no binary upload was available from this environment.

For a local self-contained build, put the supplied ZIP in donors/PVCR-6001/PVCR-6001-blocks.zip before build.cmd. The build validates the archive hash and includes it in the embedded payload. The archive is never added to firmware/manifest.json. The default CI without the archive embeds the catalog only, and the same ZIP can be inspected separately by the UI.

PVCR 5004 and original PVCR 5003: waiting for images. Add distinct model catalogs only after actual inspection. Do not invent offsets or reuse a donor as a verified recovery manifest. home/userdata may contain device identifiers, tokens or personal data; inspect/sanitize and verify redistribution rights before sharing binaries. A hash proves file integrity, not compatibility or authenticity.


v0.12: PVCR 5004 catalog added. ZIP 96882902 bytes, SHA256 bcacdd46acdc1ec76b88165cb4bf47633ffd440c5a7f51b4acdc0810bd475bdf. Optional local archive path donors/PVCR-5004/PVCR-5004-blocks.zip. Both catalogs are embedded; binaries are not committed. Select model explicitly in UI.
