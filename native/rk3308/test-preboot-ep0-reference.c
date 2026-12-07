/* SPDX-License-Identifier: MIT */
#include "preboot-ep0-reference.h"
#include <assert.h>
#include <string.h>
int main(void)
{
    struct polaris_ep0 s={0x1234,0x5678,0}; /* synthetic descriptors only */
    unsigned char snap[80]={0},out[POLARIS_EP0_CAPACITY];
    assert(polaris_ep0_request(&s,0x80,6,0x100,0,8,snap,out,sizeof(out))==8);
    assert(out[0]==18&&out[1]==1&&out[7]==64);
    assert(polaris_ep0_request(&s,0x80,6,0x100,0,18,snap,out,sizeof(out))==18);
    assert(out[8]==0x34&&out[9]==0x12&&out[10]==0x78&&out[11]==0x56);
    assert(polaris_ep0_request(&s,0x80,6,0x200,0,255,snap,out,sizeof(out))==18);
    assert(out[13]==0&&out[14]==0xff); /* no non-control endpoints */
    assert(polaris_ep0_request(&s,0xc0,0x51,0,0,80,snap,out,sizeof(out))<0);
    assert(polaris_ep0_request(&s,0,9,1,0,0,snap,out,sizeof(out))==0&&s.configured==1);
    assert(polaris_ep0_request(&s,0xc0,0x51,0,0,80,snap,out,sizeof(out))==80);
    assert(!memcmp(snap,out,sizeof(snap)));
    assert(polaris_ep0_request(&s,0x40,0x51,0,0,80,snap,out,sizeof(out))<0);
    assert(polaris_ep0_request(&s,0,9,2,0,0,snap,out,sizeof(out))<0&&s.configured==1);
    assert(polaris_ep0_request(&s,0,9,0,0,0,snap,out,sizeof(out))==0&&!s.configured);
    assert(polaris_ep0_request(&s,0x80,6,0x0f00,0,5,snap,out,sizeof(out))==5);
    assert(out[0]==5&&out[1]==15&&out[2]==33&&out[4]==1);
    assert(polaris_ep0_request(&s,0x80,6,0x0f00,0,33,snap,out,sizeof(out))==33);
    assert(out[29]==162&&out[30]==0&&out[31]==0x52);
    assert(polaris_ep0_request(&s,0xc0,0x52,0,7,162,snap,out,sizeof(out))==162);
    assert(out[8]==162&&!memcmp(out+14,"WINUSB",6));
    assert(out[30]==132&&out[34]==7&&out[36]==42&&out[80]==80);
    assert(polaris_ep0_request(&s,0xc0,0x52,0,7,10,snap,out,sizeof(out))==10);
    assert(polaris_ep0_request(&s,0xc0,0x52,1,7,162,snap,out,sizeof(out))<0);
    assert(polaris_ep0_request(&s,0xc0,0x52,0,8,162,snap,out,sizeof(out))<0);
    assert(polaris_ep0_request(&s,0x40,0x52,0,7,162,snap,out,sizeof(out))<0);
    s.vid=0;
    assert(polaris_ep0_request(&s,0x80,6,0x100,0,18,snap,out,sizeof(out))<0);
    return 0;
}
