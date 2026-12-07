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
static int raw_page(int fd,const struct mtd_info_user *g,uint64_t page,unsigned char *out)
{
    struct mtd_read_req req={0};
    req.start=page*g->writesize;
    req.len=g->writesize;req.ooblen=g->oobsize;
    req.usr_data=(uintptr_t)out;req.usr_oob=(uintptr_t)(out+g->writesize);
    req.mode=MTD_OPS_RAW;
    if(ioctl(fd,MEMREAD,&req)<0) return -1;
    if(req.ecc_stats.uncorrectable_errors){errno=EIO;return -1;}
    return 0;
}
static int read_pages(int fd,const struct mtd_info_user *g,uint64_t page,uint64_t count)
{
    if(!range(g,page,count)){errno=ERANGE;return -1;}
    size_t stride=g->writesize+g->oobsize;
    size_t size=(size_t)count*stride;
    unsigned char *a=malloc(size),*b=malloc(size);
    if(!a||!b){free(a);free(b);errno=ENOMEM;return -1;}
    int result=-1;
    for(uint64_t i=0;i<count;i++){
        /* Complementary sentinels detect a driver leaving output untouched. */
        memset(a+i*stride,0x55,stride);memset(b+i*stride,0xaa,stride);
        if(check(fd,g)||raw_page(fd,g,page+i,a+i*stride)||
           raw_page(fd,g,page+i,b+i*stride)||check(fd,g)) goto done;
        if(memcmp(a+i*stride,b+i*stride,stride)){errno=EIO;goto done;}
    }
    /* No bytes published until every page in this bounded request agrees. */
    if(fwrite(a,1,size,stdout)!=size||fflush(stdout)==EOF){errno=EIO;goto done;}
    result=0;
done:
    free(a);free(b);return result;
}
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
    g.oobsize=256;if(!geometry(&g))return 1;
    g.oobsize=128;if(geometry(&g))return 1;
    g.oobsize=224;g.size=486539264;if(geometry(&g))return 1;
    if(open_readonly("/dev/null")>=0||open_readonly("/dev/mtd0")>=0||
       open_readonly("/dev/mtd0ro/../mtd1ro")>=0)return 1;
    puts("self-test OK (no hardware)");return 0;
}
int main(int argc,char **argv)
{
    if(argc==2&&!strcmp(argv[1],"--self-test")) return selftest();
    if(argc<3 || (((strcmp(argv[1],"probe")&&strcmp(argv[1],"map"))||
       argc!=3) && (strcmp(argv[1],"read")||argc!=5))){
        fprintf(stderr,"usage: %s probe|map /dev/mtdNro\n"
                       "       %s read /dev/mtdNro PAGE COUNT (1..32)\n",argv[0],argv[0]);return 2;
    }
    uint64_t page=0,count=0;
    if(!strcmp(argv[1],"read")&&(number(argv[3],&page)||number(argv[4],&count)))return 2;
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
    }else if(!strcmp(argv[1],"map")){
        result=map_blocks(fd,&g);
    }else{
        result=read_pages(fd,&g,page,count);
    }
done:
    if(result<0)perror("MTD diagnostic stopped; no retry");
    close(fd);return result<0?1:0;
}
