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
            'SPL_BOOTROM_SUPPORT','SPL_ROCKCHIP_BACK_TO_BROM','DEBUG_UART')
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

def symbols(text):
    names={line.split()[-1] for line in text.splitlines() if len(line.split())>=3}
    if not {'board_boot_order','ramboot_load_image'} <= names:
        raise ValueError('RAM SPL symbols absent')
    bad=names & {'spl_mmc_load_image','spl_nand_load_image','spl_spi_load_image'}
    if bad:raise ValueError('storage SPL loader symbols: '+','.join(sorted(bad)))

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
    symbols('00000000 T board_boot_order\n00000100 t ramboot_load_image\n')
    try:symbols('00000000 T board_boot_order')
    except ValueError:pass
    else:raise AssertionError('missing RAM loader accepted')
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
        if 'board_boot_order(spl_boot_list);' not in text or 'failed to boot from all boot devices' not in text:
            raise SystemExit('SPL core anchors changed')
        path=a.patch_source/'arch/arm/mach-rockchip/spl-boot-order.c'
        path.write_text(patch(path.read_text()))
    if a.symbols:symbols(a.symbols.read_text())
    print('RK3308 ROCK Pi S reference config audit passed. Compile evidence only; no hardware boot or DDR/BL31 qualification.')
if __name__=='__main__':main()
