/* SPDX-License-Identifier: MIT */
/* Standalone preboot USB EP0 payload codec. No controller or storage access. */
#ifndef POLARIS_PREBOOT_USB_H
#define POLARIS_PREBOOT_USB_H
#define POLARIS_PREBOOT_BYTES 80u
#define POLARIS_PREBOOT_GET 0x51u
struct polaris_preboot_snapshot {
    unsigned int r2, r3, repeat, el;
    unsigned long long daif, sctlr, freq, base, bytes, top;
};
static inline void polaris_put_le(unsigned char *p, unsigned long long v, unsigned int n)
{
    for (unsigned int i=0;i<n;i++)p[i]=(unsigned char)(v>>(i*8));
}
static inline unsigned int polaris_preboot_crc(const unsigned char *p,unsigned int n)
{
    unsigned int c=0xffffffffu;
    for(unsigned int i=0;i<n;i++){
        c^=p[i];
        for(unsigned int j=0;j<8;j++)c=(c>>1)^((c&1u)?0xedb88320u:0);
    }
    return ~c;
}
static inline void polaris_preboot_encode(unsigned char out[POLARIS_PREBOOT_BYTES],
                                         const struct polaris_preboot_snapshot *s)
{
    for(unsigned int i=0;i<POLARIS_PREBOOT_BYTES;i++)out[i]=0;
    out[0]='P';out[1]='P';out[2]='B';out[3]='1';
    out[4]=1;out[6]=POLARIS_PREBOOT_BYTES;
    polaris_put_le(out+8,s->r2,4);polaris_put_le(out+12,s->r3,4);
    polaris_put_le(out+16,s->repeat,4);polaris_put_le(out+20,s->el,4);
    polaris_put_le(out+24,s->daif,8);polaris_put_le(out+32,s->sctlr,8);
    polaris_put_le(out+40,s->freq,8);polaris_put_le(out+48,s->base,8);
    polaris_put_le(out+56,s->bytes,8);polaris_put_le(out+64,s->top,8);
    polaris_put_le(out+76,polaris_preboot_crc(out,76),4);
}
/* USB setup arguments in CPU endian. Return -1 to stall unsupported requests.
 * The caller must handle standard enumeration separately. No OUT request,
 * offsets, memory addresses, writes, or commands are accepted. */
static inline int polaris_preboot_control(unsigned int type,unsigned int request,
        unsigned int value,unsigned int index,unsigned int length,
        const unsigned char snapshot[POLARIS_PREBOOT_BYTES],
        unsigned char *out,unsigned int capacity)
{
    if(type!=0xc0u||request!=POLARIS_PREBOOT_GET||value||index||
       length!=POLARIS_PREBOOT_BYTES||capacity<POLARIS_PREBOOT_BYTES||!snapshot||!out)
        return -1;
    for(unsigned int i=0;i<POLARIS_PREBOOT_BYTES;i++)out[i]=snapshot[i];
    return POLARIS_PREBOOT_BYTES;
}
#endif
