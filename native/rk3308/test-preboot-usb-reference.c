/* SPDX-License-Identifier: MIT */
#include <stdio.h>
#include <string.h>
#include "preboot-usb-reference.h"
int main(void)
{
    const struct polaris_preboot_snapshot s={0x6285,0,1,3,0x3c0,0x1005,24000000,0,0x20000000,0x1fe00000};
    unsigned char snap[80],out[80];
    polaris_preboot_encode(snap,&s);
    memset(out,0xa5,sizeof(out));
    if(polaris_preboot_control(0x40,0x51,0,0,80,snap,out,80)!=-1||
       polaris_preboot_control(0xc0,0x52,0,0,80,snap,out,80)!=-1||
       polaris_preboot_control(0xc0,0x51,1,0,80,snap,out,80)!=-1||
       polaris_preboot_control(0xc0,0x51,0,1,80,snap,out,80)!=-1||
       polaris_preboot_control(0xc0,0x51,0,0,79,snap,out,80)!=-1||
       polaris_preboot_control(0xc0,0x51,0,0,81,snap,out,80)!=-1||
       polaris_preboot_control(0xc0,0x51,0,0,80,snap,out,79)!=-1)return 1;
    for(unsigned int i=0;i<80;i++)if(out[i]!=0xa5)return 1;
    if(polaris_preboot_control(0xc0,0x51,0,0,80,snap,out,80)!=80||
       memcmp(snap,out,80))return 1;
    return fwrite(out,1,80,stdout)==80?0:1;
}
