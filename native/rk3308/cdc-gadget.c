/* SPDX-License-Identifier: MIT */
/* Explicit lab-only configfs CDC ACM launcher, not invoked by PID 1.
 * Requires qualified board, mounted configfs/devtmpfs and authorized IDs. */
#define _GNU_SOURCE
#include <ctype.h>
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <sys/statfs.h>
#include <sys/sysmacros.h>
#include <sys/types.h>
#include <sys/wait.h>
#include <termios.h>
#include <unistd.h>
#define ROOT "/sys/kernel/config/usb_gadget/polaris_prk1"
static int token(const char *s,size_t min,size_t max,int hex)
{
    size_t n=strlen(s);if(n<min||n>max)return 0;
    for(size_t i=0;i<n;i++)if(!(hex?isxdigit((unsigned char)s[i]):isalnum((unsigned char)s[i])))return 0;
    return 1;
}
static int profile(const char *vid,const char *pid,const char *serial)
{
    return token(vid,4,4,1)&&token(pid,4,4,1)&&token(serial,8,32,0)&&
        strcasecmp(vid,"2207")&&strcasecmp(vid,"ffff")&&strcasecmp(pid,"ffff")&&strcmp(vid,"0000")&&strcmp(pid,"0000");
}
static int put(const char *path,const char *data)
{
    int fd=open(path,O_WRONLY|O_CLOEXEC|O_NOFOLLOW);if(fd<0)return -1;
    size_t n=strlen(data);ssize_t w=write(fd,data,n);int e=errno;close(fd);
    if(w!=(ssize_t)n){errno=w<0?e:EIO;return -1;}return 0;
}
static int udc(char *out,size_t cap)
{
    DIR *d=opendir("/sys/class/udc");if(!d)return -1;
    struct dirent *entry;int count=0;
    while((entry=readdir(d))){
        if(entry->d_name[0]=='.')continue;
        if(++count>1||strlen(entry->d_name)>=cap){closedir(d);errno=EINVAL;return -1;}
        strcpy(out,entry->d_name);
    }
    closedir(d);if(count!=1){errno=ENODEV;return -1;}return 0;
}
static int cleanup(int bound)
{
    int result=0;
    if(bound&&put(ROOT "/UDC","\n")){perror("Unbind CDC gadget");return -1;}
    if(unlink(ROOT "/configs/c.1/acm.usb0")&&errno!=ENOENT)result=-1;
    const char *dirs[]={ROOT "/functions/acm.usb0",ROOT "/configs/c.1/strings/0x409",
        ROOT "/configs/c.1",ROOT "/strings/0x409",ROOT};
    for(size_t i=0;i<sizeof(dirs)/sizeof(dirs[0]);i++)
        if(rmdir(dirs[i])&&errno!=ENOENT)result=-1;
    return result;
}
int main(int argc,char **argv)
{
    if(argc==2&&!strcmp(argv[1],"--self-test")){
        if(!profile("1234","5678","TEST1234")||profile("2207","330e","TEST1234")||
            profile("1234","5678","bad/name")||profile("0000","5678","TEST1234"))return 1;
        puts("CDC profile guards OK (no hardware)");return 0;
    }
    if(argc!=5||!profile(argv[1],argv[2],argv[3])){
        fputs("usage: cdc-gadget AUTHORIZED_VID PID SERIAL /dev/mtdNro\n",stderr);return 2;
    }
    const char *mtd=argv[4];size_t n=strlen(mtd);
    if(n<11||n>14||strncmp(mtd,"/dev/mtd",8)||strcmp(mtd+n-2,"ro"))return 2;
    for(size_t i=8;i<n-2;i++)if(!isdigit((unsigned char)mtd[i]))return 2;
    if(geteuid()!=0){fputs("Root and qualified runtime required\n",stderr);return 1;}
    struct statfs fs;
    if(statfs("/sys/kernel/config",&fs)<0||fs.f_type!=0x62656570){fputs("Configfs is not mounted.\n",stderr);return 1;}
    char controller[256],vid[8],pid[8];
    if(udc(controller,sizeof(controller))){perror("Expected one UDC");return 1;}
    if(mkdir(ROOT,0700)){perror("Create fresh CDC gadget (never reuse)");return 1;}
    int bound=0,result=1;
    snprintf(vid,sizeof(vid),"0x%s",argv[1]);snprintf(pid,sizeof(pid),"0x%s",argv[2]);
    if(put(ROOT "/idVendor",vid)||put(ROOT "/idProduct",pid)||
       mkdir(ROOT "/strings/0x409",0700)||put(ROOT "/strings/0x409/serialnumber",argv[3])||
       put(ROOT "/strings/0x409/manufacturer","Polaris research")||
       put(ROOT "/strings/0x409/product","Polaris PRK1 diagnostic")||
       mkdir(ROOT "/configs/c.1",0700)||mkdir(ROOT "/configs/c.1/strings/0x409",0700)||
       put(ROOT "/configs/c.1/strings/0x409/configuration","PRK1 read only")||
       mkdir(ROOT "/functions/acm.usb0",0700)||
       symlink(ROOT "/functions/acm.usb0",ROOT "/configs/c.1/acm.usb0"))goto done;
    /* Check assigned ACM line: do not open another gadget's tty. */
    {char buf[32]={0};int f=open(ROOT "/functions/acm.usb0/port_num",O_RDONLY|O_CLOEXEC|O_NOFOLLOW);
     if(f<0)goto done;
     ssize_t got=read(f,buf,sizeof(buf)-1);close(f);
     if(got<1||strcmp(buf,"0\n")){errno=EINVAL;goto done;}}
    /* Configure raw binary mode before advertising the interface. */
    int tty=-1;
    for(int i=0;i<50;i++){
        tty=open("/dev/ttyGS0",O_RDWR|O_NOCTTY|O_CLOEXEC|O_NOFOLLOW|O_NONBLOCK);
        if(tty>=0)break;
        if(errno!=ENOENT)goto done;
        usleep(100000);
    }
    if(tty<0)goto done;
    struct stat st;struct termios t;unsigned maj=0,min=0;
    FILE *dev=fopen("/sys/class/tty/ttyGS0/dev","r");
    if(!dev){close(tty);goto done;}
    int fields=fscanf(dev,"%u:%u",&maj,&min);fclose(dev);
    if(fields!=2||fstat(tty,&st)||!S_ISCHR(st.st_mode)||major(st.st_rdev)!=maj||
       minor(st.st_rdev)!=min||tcgetattr(tty,&t)){close(tty);goto done;}
    cfmakeraw(&t);t.c_cflag|=CLOCAL|CREAD;
    if(tcsetattr(tty,TCSANOW,&t)||put(ROOT "/UDC",controller)){close(tty);goto done;}
    bound=1;
    if(fcntl(tty,F_SETFL,0)<0){close(tty);goto done;}
    /* No automatic reconnect; a single child owns the binary stream. */
    pid_t child=fork();
    if(child==0){
        if(dup2(tty,STDIN_FILENO)<0||dup2(tty,STDOUT_FILENO)<0)_exit(126);
        close(tty);
        char *const args[]={"/bin/mtd-probe","serve",(char *)mtd,NULL};
        char *const env[]={"PATH=/bin",NULL};
        execve(args[0],args,env);_exit(127);
    }
    close(tty);
    if(child<0)goto done;
    int status;pid_t waited;
    do{waited=waitpid(child,&status,0);}while(waited<0&&errno==EINTR);
    if(waited==child&&WIFEXITED(status)&&WEXITSTATUS(status)==0)result=0;
done:
    if(result)perror("CDC session ended or setup failed");
    if(cleanup(bound)){perror("CDC cleanup failed; manually inspect gadget");result=1;}
    return result;
}
