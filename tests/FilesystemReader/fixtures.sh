#!/usr/bin/env bash
set -euo pipefail
export LC_ALL=C
root="$(mktemp -d)"
trap 'rm -rf "$root"' EXIT
src="$root/source"
mkdir -p "$src/etc" "$src/nested" "$src/many"
printf 'Polaris fixture\n' > "$src/etc/config.txt"
touch "$src/empty"
ln -s etc/config.txt "$src/link"
python3 - "$src" <<'PY'
import pathlib, sys
p=pathlib.Path(sys.argv[1])
(p/'nested'/'binary.bin').write_bytes(bytes(range(256))*1024)
with (p/'nested'/'sparse.bin').open('wb') as f:
    f.write(b'first')
    f.seek(2*1024*1024)
    f.write(b'last')
for i in range(220):
    (p/'many'/f'file-{i:03}.txt').write_text(f'file {i}\n', encoding='utf-8')
PY
# Use a self-contained mke2fs configuration, not the runner's changing defaults.
cat > "$root/mke2fs.conf" <<'EOF'
[defaults]
    base_features = sparse_super,large_file,filetype,ext_attr,dir_index
    default_mntopts = acl,user_xattr
    enable_periodic_fsck = 0
    blocksize = 4096
    inode_size = 256
    inode_ratio = 16384
[fs_types]
    ext2 = {
        features = filetype
    }
    ext3 = {
        features = has_journal
    }
    ext4 = {
        features = has_journal,extent,64bit,flex_bg,huge_file,dir_nlink,extra_isize,metadata_csum
    }
EOF
export MKE2FS_CONFIG="$root/mke2fs.conf"
for spec in ext2:1024 ext3:4096 ext4:1024 ext4:4096; do
    fs="${spec%:*}"
    block="${spec#*:}"
    img="$root/$fs-$((block/1024))k.img"
    truncate -s 48M "$img"
    mke2fs -q -F -t "$fs" -b "$block" -d "$src" "$img"
    e2fsck -fn "$img"
done
cp "$root/ext2-1k.img" "$root/ext2-unclean.img"
debugfs -w -R 'set_super_value state 0' "$root/ext2-unclean.img"
cp "$root/ext4-4k.img" "$root/ext4-recovery.img"
debugfs -w -R 'set_super_value feature_incompat 0x2c6' "$root/ext4-recovery.img"
cp "$root/ext4-4k.img" "$root/ext4-unsupported.img"
debugfs -w -R 'set_super_value feature_incompat 0x2d2' "$root/ext4-unsupported.img"
cp "$root/ext4-4k.img" "$root/ext4-truncated.img"
truncate -s 8M "$root/ext4-truncated.img"
cp "$root/ext4-4k.img" "$root/ext4-cc.img"
python3 - "$root/ext4-cc.img" <<'PY'
import sys
with open(sys.argv[1],'r+b') as f:
    f.seek(-1024*1024,2)
    f.write(b'\xcc'*(1024*1024))
PY
dotnet run --project tests/FilesystemReader/FilesystemReader.csproj -c Release -- "$root" "$src"
