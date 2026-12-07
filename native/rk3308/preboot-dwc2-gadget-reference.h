/* SPDX-License-Identifier: GPL-2.0+ */
/* Included only in the separate DWC2 compile reference. No assigned USB ID. */
#include <dm.h>
#include <linux/usb/gadget.h>
#include <malloc.h>
#include <time.h>
#include <asm/cache.h>
/* Never default to Rockchip's VID/PID. Zero disables controller activation.
 * Volatile keeps the dormant integration in the linked research ELF. */
static volatile unsigned short ppb_vid,ppb_pid;
static struct polaris_ep0 ppb_state;
static struct usb_request *ppb_req;
static unsigned char ppb_snapshot[80];
static unsigned char *ppb_buffer;
static bool ppb_pending;
static void ppb_complete(struct usb_ep *ep,struct usb_request *req)
{
    ppb_pending=false;
}
static void ppb_disconnect(struct usb_gadget *g)
{
    ppb_state.configured=0;
}
static int ppb_bind(struct usb_gadget *g)
{
    ppb_req=usb_ep_alloc_request(g->ep0,0);
    if(!ppb_req)return -ENOMEM;
    ppb_buffer=memalign(ARCH_DMA_MINALIGN,ALIGN(POLARIS_EP0_CAPACITY,ARCH_DMA_MINALIGN));
    if(!ppb_buffer){usb_ep_free_request(g->ep0,ppb_req);ppb_req=NULL;return -ENOMEM;}
    ppb_req->buf=ppb_buffer;
    ppb_req->complete=ppb_complete;
    return 0;
}
static void ppb_unbind(struct usb_gadget *g)
{
    /* Reference halts rather than reusing a request that may be in flight. */
    if(ppb_pending)hang();
    if(ppb_req)usb_ep_free_request(g->ep0,ppb_req);
    free(ppb_buffer);ppb_req=NULL;ppb_buffer=NULL;
}
static int ppb_setup(struct usb_gadget *g,const struct usb_ctrlrequest *ctrl)
{
    unsigned int length=le16_to_cpu(ctrl->wLength);
    int n,ret;
    if(!ppb_req||ppb_pending)return -EBUSY;
    n=polaris_ep0_request(&ppb_state,ctrl->bRequestType,ctrl->bRequest,
        le16_to_cpu(ctrl->wValue),le16_to_cpu(ctrl->wIndex),length,
        ppb_snapshot,ppb_buffer,POLARIS_EP0_CAPACITY);
    if(n<0)return -EOPNOTSUPP;
    ppb_req->length=n;
    ppb_req->zero=(unsigned int)n<length;
    ppb_pending=true;
    ret=usb_ep_queue(g->ep0,ppb_req,0);
    if(ret)ppb_pending=false;
    return ret;
}
static struct usb_gadget_driver ppb_driver={
    .function="Polaris PPB1 reference",.speed=USB_SPEED_HIGH,
    .bind=ppb_bind,.unbind=ppb_unbind,.setup=ppb_setup,
    .disconnect=ppb_disconnect,.reset=ppb_disconnect,
};
noinline void polaris_ppb_usb_serve(const unsigned char *snapshot)
{
    struct udevice *dev=NULL;
    ulong started;
    ppb_state.vid=ppb_vid;ppb_state.pid=ppb_pid;
    if(!ppb_state.vid||!ppb_state.pid||ppb_state.vid==0x2207||ppb_state.vid==0xffff||ppb_state.pid==0xffff){
        puts("PPB1 USB disabled: no assigned identity\n");return;
    }
    memcpy(ppb_snapshot,snapshot,sizeof(ppb_snapshot));
    if(udc_device_get_by_index(0,&dev)||!dev)return;
    if(usb_gadget_register_driver(&ppb_driver))return;
    started=get_timer(0);
    while(get_timer(started)<60000){
        if(dm_usb_gadget_handle_interrupts(dev)<0)break;
    }
    /* No further boot or reuse even if the transfer is incomplete. */
    if(ppb_pending)hang();
    usb_gadget_unregister_driver(&ppb_driver);
}
