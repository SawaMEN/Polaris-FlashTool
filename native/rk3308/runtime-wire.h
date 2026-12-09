/* SPDX-License-Identifier: MIT */
/* Included after read-only MTD functions. No shell, writes or erase requests.
 * Binary stdio transport prototype, not automatic USB binding. */
#define WIRE_MAX (32u*4352u)
static uint32_t wire_get(const unsigned char *p)
{
    return (uint32_t)p[0]|((uint32_t)p[1]<<8)|((uint32_t)p[2]<<16)|((uint32_t)p[3]<<24);
}
static void wire_put(unsigned char *p,uint32_t v)
{
    for(unsigned i=0;i<4;i++)p[i]=(unsigned char)(v>>(i*8));
}
static uint32_t wire_crc(const unsigned char *p,size_t n)
{
    uint32_t c=UINT32_MAX;
    for(size_t i=0;i<n;i++){
        c^=p[i];for(unsigned j=0;j<8;j++)c=(c>>1)^((c&1)?UINT32_C(0xedb88320):0);
    }
    return ~c;
}
/* Read-only Linux-visible RAM evidence, not physical DDR or free RAM. */
#define MEMORY_BANKS 16u
#define MEMORY_BYTES (16u+MEMORY_BANKS*16u)
static void wire_put64(unsigned char *p,uint64_t v)
{
    wire_put(p,(uint32_t)v);wire_put(p+4,(uint32_t)(v>>32));
}
static int memory_parse(FILE *f,unsigned char *out)
{
    char line[512];unsigned n=0,lines=0;uint64_t last=0;
    while(fgets(line,sizeof(line),f)){
        if(++lines>4096||!strchr(line,'\n'))return -1;
        if(line[0]==' '||line[0]=='\t')continue; /* child resources, not banks */
        uint64_t a,b;int at=0;
        if(sscanf(line,"%" SCNx64 "-%" SCNx64 " : %n",&a,&b,&at)!=2||!at)continue;
        if(strcmp(line+at,"System RAM\n"))continue;
        if(b<a||b==UINT64_MAX||(!a&&!b)||a<last||n>=MEMORY_BANKS||
           a%4096||(b+1)%4096)return -1;
        wire_put64(out+16+n*16,a);wire_put64(out+24+n*16,b-a+1);
        last=b+1;n++;
    }
    if(ferror(f)||!n)return -1;
    wire_put(out+4,n);return 0;
}
static void memory_evidence(unsigned char *out,int simulated)
{
    memset(out,0,MEMORY_BYTES);
    if(simulated){
        wire_put(out,1);wire_put(out+4,1);wire_put64(out+8,UINT64_C(100663296));
        wire_put64(out+16,UINT64_C(0x40000000));wire_put64(out+24,UINT64_C(134217728));return;
    }
    struct sysinfo info;
    if(!sysinfo(&info)&&info.mem_unit&&info.totalram&&
       (uint64_t)info.totalram<=UINT64_MAX/info.mem_unit)
        wire_put64(out+8,(uint64_t)info.totalram*info.mem_unit);
    struct statfs fs;
    if(statfs("/proc",&fs)||fs.f_type!=PROC_SUPER_MAGIC)return;
    FILE *f=fopen("/proc/iomem","re");
    if(!f)return;
    int result=memory_parse(f,out);
    if(fclose(f)||result){
        memset(out+16,0,MEMORY_BANKS*16u);wire_put(out+4,0);return;
    }
    wire_put(out,1);
}
static int memory_selftest(void)
{
    unsigned char out[MEMORY_BYTES]={0};
    char fixture[]="40000000-47ffffff : System RAM\n  40008000-40100000 : Kernel code\n50000000-50ffffff : System RAM\n";
    FILE *f=fmemopen(fixture,sizeof(fixture)-1,"r");
    if(!f)return 1;
    int result=memory_parse(f,out);fclose(f);
    if(result||wire_get(out+4)!=2||wire_get(out+16)!=0x40000000||
       wire_get(out+24)!=0x08000000)return 1;
    char masked[]="00000000-00000000 : System RAM\n";
    f=fmemopen(masked,sizeof(masked)-1,"r");
    if(!f)return 1;
    result=memory_parse(f,out);fclose(f);
    return result==0;
}
/* Header: magic[4], version, opcode, status, reserved, request_id,
 * payload_length, payload_crc32, header_crc32 over first 20 bytes. */
static int wire_reply(unsigned op,unsigned status,uint32_t id,const unsigned char *data,uint32_t len)
{
    unsigned char h[24]={'P','R','K','1',1,(unsigned char)op,(unsigned char)status,0};
    wire_put(h+8,id);wire_put(h+12,len);wire_put(h+16,wire_crc(data,len));wire_put(h+20,wire_crc(h,20));
    return fwrite(h,1,sizeof(h),stdout)==sizeof(h)&&(!len||fwrite(data,1,len,stdout)==len)&&fflush(stdout)!=EOF?0:-1;
}
static int wire_serve(int fd,const struct mtd_info_user *initial,int simulated)
{
    struct mtd_info_user fixture={.type=MTD_NANDFLASH,.size=NOMINAL_BYTES,
        .writesize=4096,.erasesize=262144,.oobsize=224};
    const struct mtd_info_user *g=simulated?&fixture:initial;
    if(!g||!geometry(g)){errno=EINVAL;return -1;}
    unsigned char *out=malloc(WIRE_MAX);
    if(!out){errno=ENOMEM;return -1;}
    uint32_t previous=0;int result=-1;unsigned phase=0;
    for(;;){
        unsigned char h[24],request[8];
        size_t got=fread(h,1,sizeof(h),stdin);
        if(!got&&feof(stdin)&&!ferror(stdin)){result=0;break;}
        if(got!=sizeof(h)||memcmp(h,"PRK1",4)||h[4]!=1||h[6]||h[7]||
           wire_get(h+20)!=wire_crc(h,20)){errno=EPROTO;break;}
        uint32_t id=wire_get(h+8),len=wire_get(h+12);
        unsigned op=h[5],status=0;uint32_t size=0;
        if(!id||previous==UINT32_MAX||id!=previous+1||len>sizeof(request)||
           fread(request,1,len,stdin)!=len||wire_get(h+16)!=wire_crc(request,len)){errno=EPROTO;break;}
        previous=id;
        if((phase==0&&op!=1)||(phase==1&&op!=2)||(phase==2&&op<3)){
            (void)wire_reply(op,2,id,NULL,0);errno=EPROTO;break;
        }
        if(!simulated&&check(fd,g)){wire_reply(op,3,id,NULL,0);break;}
        if(op==1&&len==0){
            /* Synthetic sessions must never be accepted as real NAND. */
            wire_put(out,3);wire_put(out+4,simulated?1:0);size=8;
        }else if(op==2&&len==0){
            wire_put(out,g->size);wire_put(out+4,g->writesize);wire_put(out+8,g->oobsize);
            wire_put(out+12,g->erasesize);wire_put(out+16,g->flags);size=20;
        }else if(op==3&&len==8){
            uint32_t page=wire_get(request),count=wire_get(request+4);
            if(!range(g,page,count))status=2;
            else{
                size=count*(g->writesize+g->oobsize);
                if(simulated){
                    for(uint32_t i=0;i<size;i++)out[i]=(unsigned char)(page+i);
                }else if(collect_pages(fd,g,page,count,out))status=3;
            }
        }else if(op==4&&len==8){
            uint32_t block=wire_get(request),count=wire_get(request+4),total=g->size/g->erasesize;
            if(!count||count>256||block>=total||count>total-block)status=2;
            else{
                size=count;
                for(uint32_t i=0;i<count;i++){
                    if(simulated)out[i]=(unsigned char)((block+i)%17==0);
                    else{
                        __kernel_loff_t a=(__kernel_loff_t)(block+i)*g->erasesize,b=a;
                        int x=ioctl(fd,MEMGETBADBLOCK,&a),y=ioctl(fd,MEMGETBADBLOCK,&b);
                        if(x!=y||(x!=0&&x!=1)){status=3;break;}
                        out[i]=(unsigned char)x;
                    }
                }
            }
        }else if(op==5&&len==8){
            uint32_t page=wire_get(request),count=wire_get(request+4);
            if(!range(g,page,count))status=2;
            else{
                size=count*24u;
                for(uint32_t i=0;i<count;i++){
                    uint32_t values[6]={page+i,1,1,1,1,1};
                    if(!simulated&&ecc_evidence(fd,g,page+i,values)){status=3;break;}
                    for(unsigned k=0;k<6;k++)wire_put(out+i*24u+k*4u,values[k]);
                }
            }
        }else if(op==6&&len==0){
            memory_evidence(out,simulated);size=MEMORY_BYTES;
        }else if(op==7&&len==8){
            /* Fixed samples: first and last physical page of each block.
             * Not a full-page scan; no logical LBA/FTL mapping is assumed. */
            uint32_t block=wire_get(request),count=wire_get(request+4);
            uint32_t total=g->size/g->erasesize,ppb=g->erasesize/g->writesize;
            if(!count||count>32||block>=total||count>total-block||
               (!simulated&&(g->flags&MTD_WRITEABLE)))status=2;
            else{
                size=count*2u*HEALTH_WORDS*4u;
                for(uint32_t i=0;i<count&&!status;i++){
                    int marked=simulated?((block+i)%17==0):health_marked(fd,g,block+i);
                    if(marked<0){status=3;break;}
                    for(unsigned j=0;j<2;j++){
                        uint32_t page=(block+i)*ppb+(j?ppb-1:0),v[HEALTH_WORDS]={0};
                        if(simulated){
                            v[0]=page;
                            if(marked){v[1]=v[5]=HEALTH_MARKED_SKIP;v[9]=UINT32_MAX;}
                            else if((block+i)%4==1){v[1]=v[5]=HEALTH_CORRECTED;v[2]=v[3]=v[6]=v[7]=2;}
                            else if((block+i)%4==2){v[1]=HEALTH_UNCORRECTABLE;v[4]=1;v[9]=UINT32_MAX;}
                            else if((block+i)%4==3)v[9]=1;
                        }else if(health_page(fd,g,page,marked,v)){status=3;break;}
                        for(unsigned k=0;k<HEALTH_WORDS;k++)
                            wire_put(out+((i*2u+j)*HEALTH_WORDS+k)*4u,v[k]);
                    }
                }
            }
        }else status=1;
        if(!simulated&&!status&&check(fd,g))status=3;
        if(wire_reply(op,status,id,out,status?0:size)){errno=EIO;break;}
        if(status){errno=status==3?EIO:EPROTO;break;}
        if(phase<2)phase++;
    }
    free(out);return result;
}
