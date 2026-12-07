#!/usr/bin/env python3
"""Offline compile reference. No boot authority, no binary packaging."""
import argparse
from pathlib import Path
import re

REQUIRED = ('ARM64','ROCKCHIP_RK3308','ROCKCHIP_EXTERNAL_TPL','ROCKCHIP_MASKROM_IMAGE',
            'SPL','SPL_RAM_DEVICE','SPL_LOAD_FIT','SPL_ATF','SPL_ROCKCHIP_COMMON_BOARD','ENV_IS_NOWHERE')
DISABLED = ('AUTOBOOT','BOOTSTD','CMD_SAVEENV','CMD_MMC','CMD_NAND','CMD_SF','CMD_GPT',
            'CMD_USB_MASS_STORAGE','CMD_ROCKUSB','CMD_USB','USB_FUNCTION_ROCKUSB','USB_FUNCTION_FASTBOOT',
            'USB_GADGET_DOWNLOAD','SPL_MMC','SPL_MMC_WRITE','SPL_NAND_SUPPORT',
            'SPL_SPI_LOAD','SPL_SPI_FLASH_SUPPORT','SPL_USB_HOST','SPL_USB_STORAGE','SPL_DFU',
            'SPL_BOOTROM_SUPPORT','SPL_ROCKCHIP_BACK_TO_BROM','DEBUG_UART',
            'SPL_PCI_DFU','SPL_SATA','SPL_NVME','SPL_UFS','SPL_NET','SPL_ETH','SPL_NOR_SUPPORT',
            'BOOTCOUNT_LIMIT','SPL_BOOTCOUNT_LIMIT','SPL_LEGACY_IMAGE_FORMAT','SPL_RAW_IMAGE_SUPPORT')
ANCHOR = 'void board_boot_order(u32 *spl_boot_list)\n{\n\tint idx = 0;\n'
PATCH = ANCHOR + '''
	/* Polaris compile-only research: never fall back to storage/BootROM.
	 * The common SPL core initializes the remaining slots to NONE.
	 * This reference is NOT a qualified board boot image. */
	if (IS_ENABLED(CONFIG_ROCKCHIP_MASKROM_IMAGE)) {
		spl_boot_list[0] = BOOT_DEVICE_RAM;
		return;
	}
'''
def config(text):
    result={}
    for line in text.splitlines():
        if line.startswith('CONFIG_') and '=' in line:
            key,value=line[7:].split('=',1)
        elif line.startswith('# CONFIG_') and line.endswith(' is not set'):
            key,value=line[9:-11],'n'
        else:
            continue
        if key in result:raise ValueError('duplicate config '+key)
        result[key]=value
    return result

def audit(text):
    c=config(text)
    errors=[x+' must be y' for x in REQUIRED if c.get(x)!='y']
    errors += [x+' must be n/absent' for x in DISABLED if c.get(x,'n')!='n']
    errors += [x+' persistent environment forbidden' for x,v in c.items() if
               (x.startswith('ENV_IS_IN_') or x.startswith('SPL_ENV_IS_IN_')) and v!='n']
    if c.get('DEFAULT_DEVICE_TREE')!='"rockchip/rk3308-rock-pi-s"':
        errors.append('reference board changed')
    if not c.get('SPL_LOAD_FIT_ADDRESS') or int(c['SPL_LOAD_FIT_ADDRESS'],0)==0:
        errors.append('reference FIT address missing')
    return errors

def patch(text):
    if text.count(ANCHOR)!=1 or 'Polaris compile-only research' in text:
        raise ValueError('upstream boot-order anchor changed')
    return text.replace(ANCHOR,PATCH)

def patch_ram_fit_only(text):
    # The pinned reference RAM driver accepts a legacy fallback even when
    # the staging header is not FIT. Remove that entire path, not merely
    # its debug message. Exact source anchors fail closed on upstream drift.
    anchor = '\t} else {\n\t\tulong u_boot_pos = spl_get_image_pos();\n'
    end = '\n\t}\n\n\treturn ret;\n}\n#if CONFIG_IS_ENABLED(RAM_DEVICE)'
    if text.count(anchor)!=1 or text.count(end)!=1:
        raise ValueError('RAM legacy fallback anchors changed')
    start=text.index(anchor)
    stop=text.index(end,start)
    old=text[start:stop]
    if 'spl_parse_image_header(spl_image, bootdev, header)' not in old or 'map_sysmem(u_boot_pos, 0)' not in old:
        raise ValueError('RAM legacy fallback body changed')
    if text.count('#include <image.h>')!=1:
        raise ValueError('RAM includes changed')
    replacement='\t} else {\n\t\t/* Research SPL: never interpret a non-FIT staging buffer. */\n\t\treturn -EINVAL;'
    text=text[:start]+replacement+text[stop:]
    return text.replace('#include <image.h>','#include <image.h>\n#include <errno.h>')

def remove_generic_ram_loader(text):
    # Rockchip ramboot_load_image handles binman payload relocation. The
    # common RAM module is a second registered method for the same device,
    # and is unnecessary with DFU/PCI_DFU disabled in this reference.
    anchor='obj-$(CONFIG_$(PHASE_)RAM_SUPPORT) += spl_ram.o'
    if text.count(anchor)!=1:
        raise ValueError('Generic RAM module build anchor changed')
    return text.replace(anchor,'# Research reference: only Rockchip ramboot_load_image is linked.')

# Exact pinned source replacement. No patch if upstream drifts.
ROCKCHIP_RAM_OLD = "static ulong ramboot_load_read(struct spl_load_info *load, ulong sector,\n\t\t\t       ulong count, void *buf)\n{\n\tulong addr = IF_ENABLED_INT(CONFIG_SPL_LOAD_FIT,\n\t\t\t\t    CONFIG_SPL_LOAD_FIT_ADDRESS);\n\n\tmemcpy(buf, map_sysmem(addr + sector, 0), count);\n\treturn count;\n}\n\nstatic int ramboot_load_image(struct spl_image_info *spl_image,\n\t\t\t      struct spl_boot_device *bootdev)\n{\n\tstruct legacy_img_hdr *header;\n\tulong addr = IF_ENABLED_INT(CONFIG_SPL_LOAD_FIT,\n\t\t\t\t    CONFIG_SPL_LOAD_FIT_ADDRESS);\n\tulong image_pos = binman_sym(ulong, payload, image_pos);\n\tulong size = binman_sym(ulong, payload, size);\n\n\tif (addr == CFG_SYS_SDRAM_BASE || addr == CONFIG_SPL_TEXT_BASE)\n\t\treturn -ENODEV;\n\n\tif (image_pos != BINMAN_SYM_MISSING && size != BINMAN_SYM_MISSING) {\n\t\theader = map_sysmem(image_pos, 0);\n\t\tif (image_get_magic(header) == FDT_MAGIC) {\n\t\t\tmemmove(map_sysmem(addr, 0), header, size);\n\t\t\tmemset(header, 0, sizeof(*header));\n\t\t}\n\t}\n\n\theader = map_sysmem(addr, 0);\n\tif (image_get_magic(header) == FDT_MAGIC) {\n\t\tstruct spl_load_info load;\n\n\t\tspl_load_init(&load, ramboot_load_read, NULL, 1);\n\t\treturn spl_load_simple_fit(spl_image, &load, 0, header);\n\t}\n\n\treturn -ENODEV;\n}\n\n"
ROCKCHIP_RAM_NEW = "/* Compile-only reference: reads must remain within the binman FIT payload.\n * This bounds the source, not the FIT destination addresses or board RAM. */\nstruct polaris_fit_window {\n\tulong address;\n\tulong size;\n};\n\nstatic ulong ramboot_load_read(struct spl_load_info *load, ulong sector,\n\t\t\t       ulong count, void *buf)\n{\n\tconst struct polaris_fit_window *window = load->priv;\n\n\tif (!window || sector > window->size || count > window->size - sector)\n\t\treturn 0;\n\tif (!count)\n\t\treturn 0;\n\tmemcpy(buf, map_sysmem(window->address + sector, count), count);\n\treturn count;\n}\n\nstatic int ramboot_load_image(struct spl_image_info *spl_image,\n\t\t\t      struct spl_boot_device *bootdev)\n{\n\tulong addr = IF_ENABLED_INT(CONFIG_SPL_LOAD_FIT,\n\t\t\t\t    CONFIG_SPL_LOAD_FIT_ADDRESS);\n\tulong image_pos = binman_sym(ulong, payload, image_pos);\n\tulong size = binman_sym(ulong, payload, size);\n\tconst void *header;\n\tstruct polaris_fit_window window = { addr, size };\n\tstruct spl_load_info load;\n\n\tif (addr == CFG_SYS_SDRAM_BASE || addr == CONFIG_SPL_TEXT_BASE)\n\t\treturn -ENODEV;\n\n\t/* No fallback to a pre-existing, unbounded FIT at the staging address. */\n\tif (image_pos == BINMAN_SYM_MISSING || size == BINMAN_SYM_MISSING ||\n\t    size < sizeof(struct fdt_header) || size > 32UL * 1024 * 1024 ||\n\t    image_pos > ~0UL - size || addr > ~0UL - size)\n\t\treturn -EINVAL;\n\tif (image_pos < addr + size && addr < image_pos + size)\n\t\treturn -EINVAL;\n\n\theader = map_sysmem(image_pos, size);\n\tif (fdt_check_header(header) || fdt_totalsize(header) > size ||\n\t    fdt_totalsize(header) < sizeof(struct fdt_header))\n\t\treturn -EINVAL;\n\n\tmemmove(map_sysmem(addr, size), header, size);\n\theader = map_sysmem(addr, size);\n\tspl_load_init(&load, ramboot_load_read, &window, 1);\n\treturn spl_load_simple_fit(spl_image, &load, 0, (void *)header);\n}\n\n"

def bound_rockchip_fit(text):
    if text.count(ROCKCHIP_RAM_OLD)!=1 or text.count('#include <image.h>')!=1:
        raise ValueError('Rockchip FIT reader source changed')
    return text.replace(ROCKCHIP_RAM_OLD, ROCKCHIP_RAM_NEW).replace(
        '#include <image.h>', '#include <image.h>\n#include <linux/libfdt.h>\n#include <errno.h>')

def audit_core(text):
    # Verify the boot list is preinitialized to NONE and the search
    # terminates at the first NONE. Preserve the upstream fatal path.
    if not re.search(r'u32 spl_boot_list\[\]\s*=\s*\{\s*(?:BOOT_DEVICE_NONE,\s*)+\};',text):
        raise ValueError('SPL boot list initialization changed')
    if 'i < count && spl_boot_list[i] != BOOT_DEVICE_NONE' not in text:
        raise ValueError('SPL boot list termination changed')
    start=text.find('board_boot_order(spl_boot_list);')
    if start<0 or not re.search(r'if \(ret\) \{[^}]*failed to boot from all boot devices[^}]*\bhang\(\);',text[start:],re.S):
        raise ValueError('SPL fatal failure path changed')

def symbols(text):
    names={line.split()[-1] for line in text.splitlines() if len(line.split())>=3}
    if not {'board_boot_order','ramboot_load_image'} <= names:
        raise ValueError('RAM SPL symbols absent')
    bad=names & {'spl_mmc_load_image','spl_nand_load_image','spl_spi_load_image','spl_usb_load_image',
                 'spl_sata_load_image','spl_nvme_load_image','spl_ufs_load_image','spl_nor_load_image','spl_net_load_image'}
    if bad:raise ValueError('storage SPL loader symbols: '+','.join(sorted(bad)))
    registered={n for n in names if '_u_boot_list_2_spl_image_loader_2_' in n}
    if registered!={'_u_boot_list_2_spl_image_loader_2_BOOT_DEVICE_RAM0ramboot_load_image'}:
        raise ValueError('Expected exactly one registered RAM SPL loader: '+','.join(sorted(registered)))

def selftest():
    good='\n'.join('CONFIG_'+k+'=y' for k in REQUIRED)
    good+='\nCONFIG_DEFAULT_DEVICE_TREE="rockchip/rk3308-rock-pi-s"\nCONFIG_SPL_LOAD_FIT_ADDRESS=0x200000'
    assert not audit(good)
    assert audit(good+'\nCONFIG_SPL_MMC=y')
    assert audit(good+'\nCONFIG_ENV_IS_IN_NAND=y')
    assert audit(good.replace('CONFIG_SPL_RAM_DEVICE=y',''))
    assert patch(ANCHOR).count('BOOT_DEVICE_RAM')==1
    try:patch('unexpected')
    except ValueError:pass
    else:raise AssertionError('missing anchor accepted')
    fixture='#include <image.h>\n\t} else {\n\t\tulong u_boot_pos = spl_get_image_pos();\n\t\theader = map_sysmem(u_boot_pos, 0);\n\t\tret = spl_parse_image_header(spl_image, bootdev, header);\n\t}\n\n\treturn ret;\n}\n#if CONFIG_IS_ENABLED(RAM_DEVICE)'
    assert 'spl_ram.o' not in remove_generic_ram_loader('obj-$(CONFIG_$(PHASE_)RAM_SUPPORT) += spl_ram.o')
    patched=patch_ram_fit_only(fixture)
    assert 'return -EINVAL;' in patched and 'spl_parse_image_header' not in patched
    try:patch_ram_fit_only(patched)
    except ValueError:pass
    else:raise AssertionError('duplicate RAM patch accepted')
    symbols('00000000 T board_boot_order\n00000100 t ramboot_load_image\n00000200 D _u_boot_list_2_spl_image_loader_2_BOOT_DEVICE_RAM0ramboot_load_image\n')
    try:symbols('00000000 T board_boot_order')
    except ValueError:pass
    else:raise AssertionError('missing RAM loader accepted')
    fixture='#include <image.h>\n'+ROCKCHIP_RAM_OLD
    bounded=bound_rockchip_fit(fixture)
    assert 'count > window->size - sector' in bounded
    assert 'fdt_check_header(header)' in bounded
    assert 'image_pos < addr + size && addr < image_pos + size' in bounded
    assert 'spl_load_init(&load, ramboot_load_read, &window, 1)' in bounded
    try:bound_rockchip_fit(bounded)
    except ValueError:pass
    else:raise AssertionError('duplicate bounded FIT patch accepted')
    print('SPL reference audit self-test passed')

def main():
    p=argparse.ArgumentParser()
    p.add_argument('--config',type=Path)
    p.add_argument('--patch-source',type=Path)
    p.add_argument('--symbols',type=Path)
    p.add_argument('--self-test',action='store_true')
    a=p.parse_args()
    if a.self_test:selftest();return
    if not a.config:p.error('resolved config required')
    errors=audit(a.config.read_text())
    if errors:raise SystemExit('\n'.join(errors))
    if a.patch_source:
        core=a.patch_source/'common/spl/spl.c'
        # Check the expected upstream failure path before changing the boot order.
        text=core.read_text()
        audit_core(text)
        ram=a.patch_source/'common/spl/spl_ram.c'
        ram.write_text(patch_ram_fit_only(ram.read_text()))
        makefile=a.patch_source/'common/spl/Makefile'
        makefile.write_text(remove_generic_ram_loader(makefile.read_text()))
        rockchip=a.patch_source/'arch/arm/mach-rockchip/spl.c'
        if 'SPL_LOAD_IMAGE_METHOD("RAM", 0, BOOT_DEVICE_RAM, ramboot_load_image);' not in rockchip.read_text():
            raise ValueError('Rockchip RAM registration changed')
        rockchip.write_text(bound_rockchip_fit(rockchip.read_text()))
        path=a.patch_source/'arch/arm/mach-rockchip/spl-boot-order.c'
        path.write_text(patch(path.read_text()))
    if a.symbols:symbols(a.symbols.read_text())
    print('RK3308 ROCK Pi S reference config audit passed. Compile evidence only; no hardware boot or DDR/BL31 qualification.')
if __name__=='__main__':main()
