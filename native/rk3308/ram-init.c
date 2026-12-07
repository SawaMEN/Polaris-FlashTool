/* SPDX-License-Identifier: MIT */
/* Stage 0: a RAM-only init, no device discovery or NAND access. */
#define _POSIX_C_SOURCE 200809L
#include <errno.h>
#include <stdio.h>
#include <string.h>
#include <sys/types.h>
#include <sys/wait.h>
#include <unistd.h>

static int agent_selftest(void)
{
    pid_t pid=fork();
    if(pid<0)return -1;
    if(pid==0){
        char *const argv[]={"/bin/mtd-probe","--self-test",NULL};
        char *const env[]={"PATH=/bin",NULL};
        execve(argv[0],argv,env);
        _exit(127);
    }
    int status=0;
    pid_t result;
    do {result=waitpid(pid,&status,0);} while(result<0&&errno==EINTR);
    return result==pid&&WIFEXITED(status)&&WEXITSTATUS(status)==0?0:-1;
}

int main(int argc,char **argv)
{
    if(argc==2&&!strcmp(argv[1],"--self-test")){
        puts("ram-init userspace self-test OK");
        return 0;
    }
    if(getpid()!=1){
        fputs("ram-init must be PID 1\n",stderr);
        return 2;
    }
    puts("POLARIS_RAM_INIT v1: stage0; no mounts or storage probe");
    fflush(stdout);
    if(agent_selftest()==0)puts("POLARIS_RAM_READY_V1");
    else puts("POLARIS_RAM_FAILED_V1");
    fflush(stdout);
    /* PID 1 must not return; no shell, reboot or fallback to disk. */
    for(;;)pause();
}
