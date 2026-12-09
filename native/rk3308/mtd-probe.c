/* SPDX-License-Identifier: MIT */
/* Polaris RK3308 RAM runtime: read-only Linux MTD diagnostic agent.
 * This is a userspace payload, not a MaskROM loader or a physical writer. */
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <inttypes.h>
#include <mtd/mtd-user.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/sysinfo.h>
#include <sys/vfs.h>
#include <linux/magic.h>
#include <sys/stat.h>
#include <sys/sysmacros.h>
#include <unistd.h>

#define MAX_PAGES 32u
#define NOMINAL_BYTES UINT64_C(536870912)
static int number(const char *s, uint64_t *v)
{
    char *end;
    if (!s || !*s) return -1;
    for (const char *p=s; *p; ++p) if (*p<'0'||*p>'9') return -1;
    errno=0;
    unsigned long long n=strtoull(s,&end,10);
    if(errno||*end) return -1;
    *v=(uint64_t)n; return 0;
}
static int geometry(const struct mtd_info_user *g)
{
    return g->type==MTD_NANDFLASH && g->size==NOMINAL_BYTES &&
        g->writesize==4096 && g->erasesize==262144 &&
        (g->oobsize==224||g->oobsize==256);
}
static int range(const struct mtd_info_user *g,uint64_t page,uint64_t count)
{
    if(!geometry(g))return 0;
    uint64_t pages=g->size/g->writesize;
    return count>0&&count<=MAX_PAGES&&page<pages&&count<=pages-page;
}
static int open_readonly(const char *path)
{
    const char prefix[]="/dev/mtd";
    const char *suffix;
    char digits[12];
    uint64_t index;
    struct stat st;
    if(strncmp(path,prefix,sizeof(prefix)-1)) {errno=EINVAL;return -1;}
    suffix=path+sizeof(prefix)-1;
    size_t n=strlen(suffix);
    if(n<3||n>11||strcmp(suffix+n-2,"ro")) {errno=EINVAL;return -1;}
    memcpy(digits,suffix,n-2);digits[n-2]=0;
    if(number(digits,&index)||index>4095) {errno=EINVAL;return -1;}
    int fd=open(path,O_RDONLY|O_CLOEXEC|O_NOFOLLOW);
    if(fd<0) return -1;
    if(fstat(fd,&st)<0||!S_ISCHR(st.st_mode)||major(st.st_rdev)!=90||
       minor(st.st_rdev)!=index*2+1)
    {close(fd);errno=EINVAL;return -1;}
    return fd;
}
static int same(const struct mtd_info_user *a,const struct mtd_info_user *b)
{
    return a->type==b->type&&a->size==b->size&&a->writesize==b->writesize&&
        a->erasesize==b->erasesize&&a->oobsize==b->oobsize&&a->flags==b->flags;
}
static int check(int fd,const struct mtd_info_user *initial)
{
    struct mtd_info_user now={0};
    if(ioctl(fd,MEMGETINFO,&now)<0) return -1;
    if(!same(initial,&now)){errno=EIO;return -1;}
    return 0;
}
/* MEMREAD returns actual lengths and per-request ECC statistics. */
static int validate_read(const struct mtd_read_req *req,uint64_t len,uint64_t oob,
                         int status,int error,int raw)
{
    if(status<0&&!(error==EUCLEAN&&!raw&&req->ecc_stats.corrected_bitflips>0)){
        errno=error;return -1;
    }
    if(req->len!=len||req->ooblen!=oob||req->ecc_stats.uncorrectable_errors||
       (raw&&(req->ecc_stats.corrected_bitflips||req->ecc_stats.max_bitflips))){
        errno=EIO;return -1;
    }
    return 0;
}
static int read_page(int fd,const struct mtd_info_user *g,uint64_t page,unsigned char *out,
                     int raw,struct mtd_read_req_ecc_stats *stats)
{
    struct mtd_read_req req={0};
    req.start=page*g->writesize;
    req.len=g->writesize;req.ooblen=raw?g->oobsize:0;
    req.usr_data=(uintptr_t)out;req.usr_oob=raw?(uintptr_t)(out+g->writesize):0;
    req.mode=raw?MTD_OPS_RAW:MTD_OPS_PLACE_OOB;
    int status=ioctl(fd,MEMREAD,&req),error=errno;
    if(stats)*stats=req.ecc_stats;
    return validate_read(&req,g->writesize,raw?g->oobsize:0,status,error,raw);
}
static int raw_page(int fd,const struct mtd_info_user *g,uint64_t page,unsigned char *out)
{
    return read_page(fd,g,page,out,1,NULL);
}
static uint64_t bitdiff(const unsigned char *a,const unsigned char *b,size_t n)
{
    uint64_t bits=0;
    for(size_t i=0;i<n;i++)bits+=(unsigned)__builtin_popcount((unsigned)(a[i]^b[i]));
    return bits;
}
static int audit_ecc(int fd,const struct mtd_info_user *g,uint64_t page,uint64_t count)
{
    if(!range(g,page,count)){errno=ERANGE;return -1;}
    unsigned char raw_a[4352],raw_b[4352],corrected_a[4096],corrected_b[4096];
    size_t stride=g->writesize+g->oobsize;
    if(puts("page,raw_repeat,corrected_repeat,raw_vs_corrected_bits,corrected_a,max_a,uncorrectable_a,corrected_b,max_b,uncorrectable_b,state")==EOF)return -1;
    for(uint64_t i=0;i<count;i++){
        struct mtd_read_req_ecc_stats a={0},b={0};
        memset(raw_a,0x55,stride);memset(raw_b,0xaa,stride);
        memset(corrected_a,0x55,g->writesize);memset(corrected_b,0xaa,g->writesize);
        if(check(fd,g)||raw_page(fd,g,page+i,raw_a)||raw_page(fd,g,page+i,raw_b)||check(fd,g))return -1;
        if(memcmp(raw_a,raw_b,stride)){errno=EIO;return -1;}
        int first=read_page(fd,g,page+i,corrected_a,0,&a),error=errno;
        if(first<0){
            if(printf("%" PRIu64 ",1,0,,%u,%u,%u,,,,corrected-read-error\n",page+i,a.corrected_bitflips,a.max_bitflips,a.uncorrectable_errors)<0||fflush(stdout)==EOF){errno=EIO;return -1;}
            errno=error;return -1;
        }
        int second=read_page(fd,g,page+i,corrected_b,0,&b);error=errno;
        if(second<0){
            if(printf("%" PRIu64 ",1,0,,%u,%u,%u,%u,%u,%u,corrected-repeat-error\n",page+i,a.corrected_bitflips,a.max_bitflips,a.uncorrectable_errors,b.corrected_bitflips,b.max_bitflips,b.uncorrectable_errors)<0||fflush(stdout)==EOF){errno=EIO;return -1;}
            errno=error;return -1;
        }
        if(check(fd,g))return -1;
        int equal=!memcmp(corrected_a,corrected_b,g->writesize);
        if(printf("%" PRIu64 ",1,%d,%" PRIu64 ",%u,%u,%u,%u,%u,%u,%s\n",page+i,equal,
                  bitdiff(raw_a,corrected_a,g->writesize),a.corrected_bitflips,a.max_bitflips,a.uncorrectable_errors,
                  b.corrected_bitflips,b.max_bitflips,b.uncorrectable_errors,equal?"observed":"unstable")<0||
           fflush(stdout)==EOF){errno=EIO;return -1;}
        if(!equal){errno=EIO;return -1;}
    }
    return 0;
}
static int collect_pages(int fd,const struct mtd_info_user *g,uint64_t page,uint64_t count,unsigned char *a)
{
    if(!range(g,page,count)){errno=ERANGE;return -1;}
    size_t stride=g->writesize+g->oobsize;
    size_t size=(size_t)count*stride;
    unsigned char *b=malloc(size);
    if(!b){errno=ENOMEM;return -1;}
    int result=-1;
    for(uint64_t i=0;i<count;i++){
        /* Complementary sentinels detect a driver leaving output untouched. */
        memset(a+i*stride,0x55,stride);memset(b+i*stride,0xaa,stride);
        if(check(fd,g)||raw_page(fd,g,page+i,a+i*stride)||
           raw_page(fd,g,page+i,b+i*stride)||check(fd,g)) goto done;
        if(memcmp(a+i*stride,b+i*stride,stride)){errno=EIO;goto done;}
    }
    result=0;
done:
    free(b);return result;
}
static int read_pages(int fd,const struct mtd_info_user *g,uint64_t page,uint64_t count)
{
    if(!range(g,page,count)){errno=ERANGE;return -1;}
    size_t size=(size_t)count*(g->writesize+g->oobsize);
    unsigned char *a=malloc(size);
    if(!a){errno=ENOMEM;return -1;}
    int result=collect_pages(fd,g,page,count,a);
    if(!result&&(fwrite(a,1,size,stdout)!=size||fflush(stdout)==EOF)){errno=EIO;result=-1;}
    free(a);return result;
}
/* Successful records only; any short/unstable/uncorrectable read aborts
 * the complete request before its evidence is published. */
static int ecc_evidence(int fd,const struct mtd_info_user *g,uint32_t page,uint32_t values[6])
{
    unsigned char raw_a[4352],raw_b[4352],a[4096],b[4096];
    struct mtd_read_req_ecc_stats first={0},second={0};
    size_t stride=g->writesize+g->oobsize;
    memset(raw_a,0x55,stride);memset(raw_b,0xaa,stride);
    memset(a,0x55,g->writesize);memset(b,0xaa,g->writesize);
    if(check(fd,g)||raw_page(fd,g,page,raw_a)||raw_page(fd,g,page,raw_b)||check(fd,g))return -1;
    if(memcmp(raw_a,raw_b,stride)){errno=EIO;return -1;}
    if(read_page(fd,g,page,a,0,&first)||read_page(fd,g,page,b,0,&second)||check(fd,g))return -1;
    if(memcmp(a,b,g->writesize)||first.max_bitflips>first.corrected_bitflips||
       second.max_bitflips>second.corrected_bitflips){errno=EIO;return -1;}
    values[0]=page;values[1]=(uint32_t)bitdiff(raw_a,a,g->writesize);
    values[2]=first.corrected_bitflips;values[3]=first.max_bitflips;
    values[4]=second.corrected_bitflips;values[5]=second.max_bitflips;
    return 0;
}
/* PRK1 v3: media health, not recovered data. Documented ECC errors are
 * evidence; unexpected ioctl errors, short transfers and geometry changes
 * remain fatal. Do not compare undefined/unrecoverable page buffers. */
#define HEALTH_WORDS 10u
enum health_state { HEALTH_CLEAN=0, HEALTH_CORRECTED=1,
                    HEALTH_UNCORRECTABLE=2, HEALTH_MARKED_SKIP=3 };
static int health_status(const struct mtd_read_req *req,uint32_t page_bytes,
                         int status,int error,uint32_t *state)
{
    const struct mtd_read_req_ecc_stats *s=&req->ecc_stats;
    if(req->len!=page_bytes||req->ooblen!=0||
       s->corrected_bitflips>page_bytes*8u||s->max_bitflips>s->corrected_bitflips||
       s->uncorrectable_errors>page_bytes/512u){errno=EIO;return -1;}
    if(status<0&&error==EBADMSG&&s->uncorrectable_errors){
        *state=HEALTH_UNCORRECTABLE;return 0;
    }
    if(s->uncorrectable_errors||
       (status<0&&!(error==EUCLEAN&&s->corrected_bitflips))){errno=status<0?error:EIO;return -1;}
    *state=s->corrected_bitflips?HEALTH_CORRECTED:HEALTH_CLEAN;
    return 0;
}
static int health_attempt(int fd,const struct mtd_info_user *g,uint32_t page,
                          unsigned char *buf,uint32_t result[4])
{
    struct mtd_read_req req={0};
    req.start=(uint64_t)page*g->writesize;req.len=g->writesize;
    req.usr_data=(uintptr_t)buf;req.mode=MTD_OPS_PLACE_OOB;
    int status=ioctl(fd,MEMREAD,&req),error=errno;
    if(health_status(&req,g->writesize,status,error,&result[0]))return -1;
    result[1]=req.ecc_stats.corrected_bitflips;
    result[2]=req.ecc_stats.max_bitflips;
    result[3]=req.ecc_stats.uncorrectable_errors;return 0;
}
static int health_page(int fd,const struct mtd_info_user *g,uint32_t page,
                       int marked,uint32_t out[HEALTH_WORDS])
{
    memset(out,0,HEALTH_WORDS*sizeof(*out));out[0]=page;out[9]=UINT32_MAX;
    if(marked){out[1]=out[5]=HEALTH_MARKED_SKIP;return 0;}
    unsigned char a[4096],b[4096];
    memset(a,0x55,sizeof(a));memset(b,0xaa,sizeof(b));
    if(check(fd,g)||health_attempt(fd,g,page,a,out+1)||
       health_attempt(fd,g,page,b,out+5)||check(fd,g))return -1;
    if(out[1]<HEALTH_UNCORRECTABLE&&out[5]<HEALTH_UNCORRECTABLE)
        out[9]=(uint32_t)bitdiff(a,b,g->writesize);
    return 0;
}
static int health_marked(int fd,const struct mtd_info_user *g,uint32_t block)
{
    __kernel_loff_t a=(__kernel_loff_t)block*g->erasesize,b=a;
    int x=ioctl(fd,MEMGETBADBLOCK,&a),y=ioctl(fd,MEMGETBADBLOCK,&b);
    if(x!=y||(x!=0&&x!=1)){errno=EIO;return -1;}return x;
}
#include "runtime-wire.h"
static int map_blocks(int fd,const struct mtd_info_user *g)
{
    if(check(fd,g)) return -1;
    puts("block,offset,driver_badblock");
    for(uint64_t n=0;n<g->size/g->erasesize;n++){
        __kernel_loff_t a=(__kernel_loff_t)(n*g->erasesize),b=a;
        int x=ioctl(fd,MEMGETBADBLOCK,&a);
        if(x<0) return -1;
        int y=ioctl(fd,MEMGETBADBLOCK,&b);
        if(y<0) return -1;
        if(x!=y||(x!=0&&x!=1)){errno=EIO;return -1;}
        if(printf("%" PRIu64 ",%" PRIu64 ",%d\n",n,n*g->erasesize,x)<0) return -1;
    }
    if(check(fd,g)||fflush(stdout)==EOF) return -1;
    return 0;
}
static int selftest(void)
{
    uint64_t v=0;
    struct mtd_info_user g={.type=MTD_NANDFLASH,.size=NOMINAL_BYTES,
        .writesize=4096,.erasesize=262144,.oobsize=224};
    if(!geometry(&g)||!range(&g,0,32)||!range(&g,131071,1)||
       range(&g,131071,2)||range(&g,0,33)||range(&g,0,0)||
       range(&g,UINT64_MAX,1)||number("18446744073709551615",&v)||
       v!=UINT64_MAX||!number("18446744073709551616",&v)||!number("-1",&v)||
       !number(" 1",&v)||!number("1x",&v)||!number("",&v)) return 1;
    struct mtd_read_req req={.len=4096,.ooblen=224};
    if(validate_read(&req,4096,224,0,0,1))return 1;
    req.len=4095;if(!validate_read(&req,4096,224,0,0,1))return 1;
    req.len=4096;req.ooblen=0;req.ecc_stats.corrected_bitflips=2;req.ecc_stats.max_bitflips=2;
    if(validate_read(&req,4096,0,-1,EUCLEAN,0)||!validate_read(&req,4096,0,-1,EUCLEAN,1))return 1;
    req.ecc_stats.uncorrectable_errors=1;
    if(!validate_read(&req,4096,0,-1,EBADMSG,0)||!validate_read(&req,4096,0,0,0,0))return 1;
    uint32_t health=99;
    if(health_status(&req,4096,-1,EBADMSG,&health)||health!=HEALTH_UNCORRECTABLE||
       !health_status(&req,4096,0,0,&health))return 1;
    req.ecc_stats.uncorrectable_errors=0;
    if(health_status(&req,4096,-1,EUCLEAN,&health)||health!=HEALTH_CORRECTED||
       !health_status(&req,4096,-1,EIO,&health))return 1;
    req.ecc_stats.corrected_bitflips=0;req.ecc_stats.max_bitflips=0;
    if(health_status(&req,4096,0,0,&health)||health!=HEALTH_CLEAN||
       !health_status(&req,4096,-1,EBADMSG,&health))return 1;
    req.len=4095;if(!health_status(&req,4096,0,0,&health))return 1;
    const unsigned char x[]={0,255,1},y[]={255,0,0};
    if(bitdiff(x,y,sizeof(x))!=17)return 1;
    g.oobsize=256;if(!geometry(&g))return 1;
    g.oobsize=128;if(geometry(&g))return 1;
    g.oobsize=224;g.size=486539264;if(geometry(&g))return 1;
    if(open_readonly("/dev/null")>=0||open_readonly("/dev/mtd0")>=0||
       open_readonly("/dev/mtd0ro/../mtd1ro")>=0)return 1;
    if(memory_selftest())return 1;
    puts("self-test OK (no hardware)");return 0;
}
int main(int argc,char **argv)
{
    if(argc==2&&!strcmp(argv[1],"--self-test")) return selftest();
    if(argc==2&&!strcmp(argv[1],"memory")){
        unsigned char out[MEMORY_BYTES];memory_evidence(out,0);
        return fwrite(out,1,sizeof(out),stdout)==sizeof(out)&&fflush(stdout)!=EOF?0:1;
    }
    if(argc==2&&!strcmp(argv[1],"serve-test"))return wire_serve(-1,NULL,1);
    int simple=argc==3&&(!strcmp(argv[1],"probe")||!strcmp(argv[1],"map")||!strcmp(argv[1],"serve"));
    int ranged=argc==5&&(!strcmp(argv[1],"read")||!strcmp(argv[1],"ecc"));
    if(!simple&&!ranged){
        fprintf(stderr,"usage: %s probe|map /dev/mtdNro\n"
                       "       %s read|ecc /dev/mtdNro PAGE COUNT (1..32)\n",argv[0],argv[0]);return 2;
    }
    uint64_t page=0,count=0;
    if(ranged&&(number(argv[3],&page)||number(argv[4],&count)))return 2;
    int fd=open_readonly(argv[2]);
    if(fd<0){perror("read-only MTD open");return 1;}
    struct mtd_info_user g={0};
    int result=-1;
    if(ioctl(fd,MEMGETINFO,&g)<0)goto done;
    if(!strcmp(argv[1],"probe")){
        printf("{\"schema\":1,\"type\":%u,\"size\":%u,\"page\":%u,\"oob\":%u,"
               "\"erase\":%u,\"flags\":%u,\"candidate_geometry\":%s}\n",
               g.type,g.size,g.writesize,g.oobsize,g.erasesize,g.flags,geometry(&g)?"true":"false");
        result=fflush(stdout)==EOF?-1:0;
    }else if(!geometry(&g)){
        errno=EINVAL;
    }else if(!strcmp(argv[1],"serve")){
        result=wire_serve(fd,&g,0);
    }else if(!strcmp(argv[1],"map")){
        result=map_blocks(fd,&g);
    }else if(!strcmp(argv[1],"ecc")){
        result=audit_ecc(fd,&g,page,count);
    }else{
        result=read_pages(fd,&g,page,count);
    }
done:
    if(result<0)perror("MTD diagnostic stopped; no retry");
    close(fd);return result<0?1:0;
}
