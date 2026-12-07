/* SPDX-License-Identifier: MIT */
/* Explicit stage1 CDC launcher. Requires qualified board boot and RAM-only
 * sysfs/devtmpfs/configfs mounts. Not called by stage0 PID 1. */
#define _GNU_SOURCE
#include <ctype.h>
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <sys/statfs.h>
#include <sys/sysmacros.h>
#include <sys/wait.h>
#include <termios.h>
#include <unistd.h>

#define ROOT "/sys/kernel/config/usb_gadget/polaris_prk1"
static int hex4(const char *s)
{
    if(strlen(s)!=4)return 0;
    for(int i=0;i<4;i++)if(!isxdigit((unsigned char)s[i]))return 0;
    return strcmp(s,"0000")&&strcasecmp(s,"ffff");
}
static int identity(const char *vid,const char *pid)
{
    return hex4(vid)&&hex4(pid)&&!(strcasecmp(vid,"2207")==0&&strcasecmp(pid,"330e")==0);
}
static int one_udc(char *out,size_t cap)
{
    DIR *dir=opendir("/sys/class/udc");
    if(!dir)return -1;
    int count=0;struct dirent *e;
    while((e=readdir(dir))){
        if(e->d_name[0]=='.')continue;
        if(++count>1||strlen(e->d_name)>=cap){count=-1;break;}
        for(const char *p=e->d_name;*p;p++)if(!isalnum((unsigned char)*p)&&*p!='.'&&*p!='-'&&*p!='_'){count=-1;break;}
        if(count<0)break;
        strcpy(out,e->d_name);
    }
    closedir(dir);if(count!=1){errno=ENODEV;return -1;}return 0;
}
static int set(const char *path,const char *value)
{
    int fd=open(path,O_WRONLY|O_CLOEXEC|O_NOFOLLOW);
    if(fd<0)return -1;
    size_t n=strlen(value);ssize_t done=write(fd,value,n);int err=errno;
    close(fd);if(done!=(ssize_t)n){errno=done<0?err:EIO;return -1;}return 0;
}
static int mtd_name(const char *p)
{
    if(strncmp(p,"/dev/mtd",8))return 0;
    p+=8;size_t n=strlen(p);
    if(n<3||n>6||strcmp(p+n-2,"ro"))return 0;
    unsigned v=0;for(size_t i=0;i<n-2;i++){
        if(p[i]<'0'||p[i]>'9')return 0;
        v=v*10+(unsigned)(p[i]-'0');
    }
    return v<=4095;
}
static int selftest(void)
{
    if(!identity("1234","abcd")||identity("2207","330E")||identity("0","abcd")||
       identity("0000","abcd")||identity("ffff","abcd")||!mtd_name("/dev/mtd0ro")||
       mtd_name("/dev/mtd0")||mtd_name("/dev/mtd0ro/../mtd1ro")||mtd_name("/dev/mtd4096ro"))return 1;
    puts("CDC launcher input self-test OK (no USB)");return 0;
}
int main(int argc,char **argv)
{
    if(argc==2&&!strcmp(argv[1],"--self-test"))return selftest();
    if(argc!=4||!identity(argv[1],argv[2])||!mtd_name(argv[3])){
        fputs("usage: cdc-start ASSIGNED_VID_HEX ASSIGNED_PID_HEX /dev/mtdNro\n",stderr);return 2;
    }
    struct statfs fs;char udc[256],vid[7],pid[7];
    if(geteuid()!=0||statfs("/sys/kernel/config",&fs)<0||fs.f_type!=0x62656570||
       one_udc(udc,sizeof(udc))){fputs("Qualified configfs and exactly one UDC required.\n",stderr);return 1;}
    /* Never take over an existing gadget or other active USB serial function. */
    struct stat st;
    if(lstat("/dev/ttyGS0",&st)==0||errno!=ENOENT){fputs("ttyGS0 already exists or cannot be checked.\n",stderr);return 1;}
    if(mkdir(ROOT,0700)<0){perror("create own gadget");return 1;}
    int result=1,tty=-1,bound=0,linked=0;
    snprintf(vid,sizeof(vid),"0x%s",argv[1]);snprintf(pid,sizeof(pid),"0x%s",argv[2]);
    if(set(ROOT "/idVendor",vid)||set(ROOT "/idProduct",pid)||
       mkdir(ROOT "/strings/0x409",0700)||set(ROOT "/strings/0x409/manufacturer","Polaris research")||
       set(ROOT "/strings/0x409/product","Polaris PRK1 diagnostic")||
       set(ROOT "/strings/0x409/serialnumber","PRK1-RESEARCH")||
       mkdir(ROOT "/configs/c.1",0700)||mkdir(ROOT "/functions/acm.usb0",0700)||
       symlink(ROOT "/functions/acm.usb0",ROOT "/configs/c.1/acm.usb0"))goto done;
    linked=1;
    /* Configure raw binary mode before advertising the USB interface. */
    for(int i=0;i<50;i++){
        tty=open("/dev/ttyGS0",O_RDWR|O_NOCTTY|O_NONBLOCK|O_CLOEXEC|O_NOFOLLOW);
        if(tty>=0)break;
        if(errno!=ENOENT)goto done;
        usleep(100000);
    }
    if(tty<0||fstat(tty,&st)||!S_ISCHR(st.st_mode))goto done;
    unsigned maj=0,min=0;
    FILE *dev=fopen("/sys/class/tty/ttyGS0/dev","r");
    if(!dev)goto done;
    int fields=fscanf(dev,"%u:%u",&maj,&min);fclose(dev);
    if(fields!=2||major(st.st_rdev)!=maj||minor(st.st_rdev)!=min)goto done;
    struct termios mode;
    if(tcgetattr(tty,&mode)<0)goto done;
    cfmakeraw(&mode);mode.c_cflag|=CLOCAL|CREAD;
    if(tcsetattr(tty,TCSANOW,&mode)<0||set(ROOT "/UDC",udc))goto done;
    bound=1;
    int flags=fcntl(tty,F_GETFL);
    if(flags<0||fcntl(tty,F_SETFL,flags&~O_NONBLOCK)<0)goto done;
    fputs("PRK1 CDC bound; one session only\n",stderr);
    pid_t child=fork();
    if(child==0){
        if(dup2(tty,STDIN_FILENO)<0||dup2(tty,STDOUT_FILENO)<0)_exit(126);
        if(tty>STDERR_FILENO)close(tty);
        char *const args[]={"/bin/mtd-probe","serve",argv[3],NULL};
        char *const env[]={"PATH=/bin",NULL};
        execve(args[0],args,env);_exit(127);
    }
    if(child<0)goto done;
    close(tty);tty=-1;
    int status;pid_t wait;
    do{wait=waitpid(child,&status,0);}while(wait<0&&errno==EINTR);
    if(wait==child&&WIFEXITED(status)&&WEXITSTATUS(status)==0)result=0;
done:
    if(result)fputs("CDC session stopped; no retry\n",stderr);
    if(tty>=0)close(tty);
    if(bound&&set(ROOT "/UDC","\n")){perror("unbind gadget");result=1;}
    if(linked)unlink(ROOT "/configs/c.1/acm.usb0");
    rmdir(ROOT "/functions/acm.usb0");rmdir(ROOT "/configs/c.1");
    rmdir(ROOT "/strings/0x409");rmdir(ROOT);
    return result;
}
