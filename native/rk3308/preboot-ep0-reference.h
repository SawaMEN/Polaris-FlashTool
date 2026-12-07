/* SPDX-License-Identifier: MIT */
/* Portable, zero non-control endpoint USB descriptor and request policy. */
#ifndef POLARIS_EP0_H
#define POLARIS_EP0_H
#include "preboot-usb-reference.h"
#include "preboot-msos-reference.h"
struct polaris_ep0 {
    unsigned short vid,pid;
    unsigned char configured;
};
static inline int polaris_ep0_request(struct polaris_ep0 *s,unsigned int type,
        unsigned int req,unsigned int value,unsigned int index,unsigned int length,
        const unsigned char *snapshot,unsigned char *out,unsigned int cap)
{
    if(!s||!s->vid||!s->pid||!out||cap<POLARIS_EP0_CAPACITY)return -1;
    if(type==0xc0&&req==POLARIS_PREBOOT_GET)return s->configured?
        polaris_preboot_control(type,req,value,index,length,snapshot,out,cap):-1;
    unsigned char device[]={18,1,0x10,0x02,0,0,0,64,
        (unsigned char)s->vid,(unsigned char)(s->vid>>8),
        (unsigned char)s->pid,(unsigned char)(s->pid>>8),0,1,0,0,0,1};
    unsigned char config[]={9,2,18,0,1,1,0,0x80,1,9,4,0,0,0,0xff,0x50,1,0};
    unsigned char qualifier[]={10,6,0x10,2,0,0,0,64,1,0};
    const unsigned char *src=0;
    unsigned int n=0;
    if(type==0xc0&&req==POLARIS_MSOS_VENDOR&&!value&&index==7){
        src=polaris_msos20;n=sizeof(polaris_msos20);
    }else if(type==0x80&&req==6&&!index){
        if(value==0x0100){src=device;n=sizeof(device);}
        else if(value==0x0200||value==0x0700){if(value==0x0700)config[1]=7;src=config;n=sizeof(config);}
        else if(value==0x0f00){src=polaris_bos;n=sizeof(polaris_bos);}
        else if(value==0x0600){src=qualifier;n=sizeof(qualifier);}
        else return -1;
    }else if(type==0&&req==9&&!index&&!length&&value<=1){
        s->configured=(unsigned char)value;return 0;
    }else if(type==0x80&&req==8&&!value&&!index&&length==1){
        out[0]=s->configured;return 1;
    }else if(type==0x81&&req==10&&!value&&!index&&length==1&&s->configured){
        out[0]=0;return 1;
    }else if(type==1&&req==11&&!value&&!index&&!length&&s->configured){
        return 0;
    }else return -1;
    if(n>length)n=length;
    for(unsigned int i=0;i<n;i++)out[i]=src[i];
    return (int)n;
}
#endif
