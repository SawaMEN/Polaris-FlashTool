param([Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$work=Join-Path $root '.cache/wdi-build'
New-Item -ItemType Directory -Force $work,$Destination | Out-Null
$Destination=(Resolve-Path -LiteralPath $Destination).Path
$work=(Resolve-Path -LiteralPath $work).Path
function Run-Native([string]$Exe,[string[]]$Arguments) {
    & $Exe @Arguments
    if($LASTEXITCODE -ne 0){throw "$Exe failed with code $LASTEXITCODE"}
}
function Fetch-Pinned([string]$Url,[string]$Path,[string]$Sha,[long]$Bytes) {
    if(!(Test-Path -LiteralPath $Path) -or (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Sha) {
        Invoke-WebRequest -UseBasicParsing $Url -OutFile $Path
    }
    if((Get-Item -LiteralPath $Path).Length -ne $Bytes -or (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Sha){throw "Pinned driver archive mismatch: $Path"}
}
function Get-Source([string]$Repo,[string]$Tag,[string]$Commit,[string]$Dir) {
    if(Test-Path -LiteralPath $Dir){Remove-Item -LiteralPath $Dir -Recurse -Force}
    Run-Native 'git' @('clone','--quiet','--depth','1','--branch',$Tag,("https://github.com/"+$Repo+".git"),$Dir)
    $head=(& git -C $Dir rev-parse HEAD).Trim()
    if($LASTEXITCODE -ne 0 -or $head -ne $Commit){throw "Source revision mismatch: $Repo"}
}
$toolDirs=@()
if($env:POLARIS_GCC_DIR){$toolDirs+=$env:POLARIS_GCC_DIR}
$toolDirs+=@((Join-Path $env:SystemDrive 'msys64/ucrt64/bin'),(Join-Path $env:SystemDrive 'msys64/mingw64/bin'))
$toolDir=$toolDirs | Where-Object {Test-Path -LiteralPath (Join-Path $_ 'gcc.exe')} | Select-Object -First 1
if(!$toolDir){throw 'Building the USB driver installer requires the MSYS2 x64 UCRT64 or MinGW64 GCC toolchain (POLARIS_GCC_DIR).'}
$gcc=Join-Path $toolDir 'gcc.exe'
$windres=Join-Path $toolDir 'windres.exe'
$env:PATH="$toolDir;$env:PATH"
$seven=Get-Command 7z.exe -ErrorAction SilentlyContinue
$sevenPath=if($seven){$seven.Source}else{Join-Path $env:ProgramFiles '7-Zip/7z.exe'}
$lib0Zip=Join-Path $work 'libusb-win32-bin-1.4.0.0.zip'
$libkZip=Join-Path $work 'libusbK-3.1.0.0-bin.7z'
Fetch-Pinned 'https://github.com/mcuee/libusb-win32/releases/download/release_1.4.0.0/libusb-win32-bin-1.4.0.0.zip' $lib0Zip '9950b7a226e3ea387365c046d13b68bd0b0b18c015c034363601ff601c5b5585' 2583710
Fetch-Pinned 'https://github.com/mcuee/libusbk/releases/download/V3.1.0.0/libusbK-3.1.0.0-bin.7z' $libkZip '38605d8d5a86f408a4b7bec60f6d4a096050eee72f89a63a8d5be125252d3fe7' 6533139
$lib0Extract=Join-Path $work 'libusb0'
$libkExtract=Join-Path $work 'libusbk'
foreach($dir in @($lib0Extract,$libkExtract)){if(Test-Path -LiteralPath $dir){Remove-Item -LiteralPath $dir -Recurse -Force}}
Expand-Archive -LiteralPath $lib0Zip -DestinationPath $lib0Extract
Run-Native $sevenPath @('x','-y',"-o$libkExtract",$libkZip)
$lib0=Join-Path $lib0Extract 'libusb-win32-bin-1.4.0.0'
$libk=Join-Path $libkExtract 'libusbK-3.1.0.0-bin/bin'
if(!(Test-Path -LiteralPath (Join-Path $lib0 'bin/amd64/libusb0.sys')) -or !(Test-Path -LiteralPath (Join-Path $libk 'sys/amd64/libusbK.sys'))){throw 'Unexpected driver archive layout'}
$src=Join-Path $work 'libwdi'
$source0=Join-Path $work 'libusb0-source'
Get-Source 'pbatard/libwdi' 'v1.5.1' '9b23b82a2dd1cbffc16d46c212f92c6bf8c0c602' $src
Get-Source 'mcuee/libusb-win32' 'release_1.4.0.0' '6d99cb91fdf6eace83f06d5a6ce4c8b510dbca08' $source0
$native=Join-Path $src 'libwdi'
$utf8=New-Object System.Text.UTF8Encoding($false)
# Windows 10/11 already provide WinUSB and KMDF. Exclude legacy WDK co-installers.
$header=Join-Path $native 'embedder_files.h'
$source=[IO.File]::ReadAllText($header)
$marker=[regex]'(?s)// WinUSB\r?\n#if defined\(WDK_DIR\).*?#endif[ \t]*// WDK_DIR\r?\n'
if($marker.Matches($source).Count -ne 1){throw 'Unexpected upstream WinUSB block'}
[IO.File]::WriteAllText($header,$marker.Replace($source,("// In-box WinUSB"+[Environment]::NewLine),1),$utf8)
foreach($name in @('winusb.inf.in','libusbk.inf.in','winusb.cat.in','libusbk.cat.in')){
    $file=Join-Path $native $name
    $keep=New-Object 'System.Collections.Generic.List[string]'
    $omitSection=$false
    foreach($line in [IO.File]::ReadAllLines($file)){
        if($line -match '^\s*\[(?<section>[^\]]+)\]'){$omitSection=$Matches.section -match '(?i)coinstaller'}
        if(!$omitSection -and $line -notmatch '(?i)coinstaller'){$keep.Add($line)}
    }
    [IO.File]::WriteAllLines($file,$keep,$utf8)
}
# WinUSB is in-box; use a fixed INF package version if no coinstaller metadata exists.
$libwdiC=Join-Path $native 'libwdi.c'
$code=[IO.File]::ReadAllText($libwdiC)
$old='file_time.dwHighDateTime = driver_version[driver_type].dwFileDateMS;'
if(([regex]::Matches($code,[regex]::Escape($old))).Count -ne 1){throw 'Unexpected libwdi version token'}
$replacement='if (driver_type == WDI_WINUSB && driver_version[driver_type].dwFileVersionMS == 0) { driver_version[driver_type].dwFileVersionMS = (6U << 16) | 1U; driver_version[driver_type].dwFileVersionLS = (7600U << 16) | 16385U; }'
[IO.File]::WriteAllText($libwdiC,$code.Replace($old,($replacement+[Environment]::NewLine+$old)),$utf8)
$include=Join-Path $work 'include'
New-Item -ItemType Directory -Force $include | Out-Null
$lib0C=$lib0.Replace('\','/')
$libkC=$libk.Replace('\','/')
@"
#define WDK_DIR "inbox-winusb"
#define WDF_VER 1011
#define COINSTALLER_DIR "wdf"
#define X64_DIR "x64"
#define LIBUSB0_DIR "$lib0C"
#define LIBUSBK_DIR "$libkC"
#define OPT_M64
#define ENABLE_LOGGING 1
"@ | Set-Content -LiteralPath (Join-Path $include 'config.h') -Encoding Ascii
$flags=@('-O2','-m64','-D_WIN64',"-I$include","-I$src","-I$native")
Push-Location $native
try {
    Run-Native $gcc ($flags+@('installer.c','-o','installer_x64.exe','-static','-lsetupapi','-lnewdev','-lole32'))
    Run-Native $gcc ($flags+@('embedder.c','-o','embedder.exe'))
    Run-Native (Join-Path $native 'embedder.exe') @('embedded.h')
    Run-Native $windres @('-i','libwdi.rc','-o','libwdi_rc.o')
    $objects=@()
    foreach($file in @('logging','tokenizer','vid_data','pki','libwdi_dlg','libwdi')){
        $object=$file+'.o'
        Run-Native $gcc ($flags+@('-c',($file+'.c'),'-o',$object))
        $objects+=$object
    }
    Run-Native $gcc ($flags+@('-municode',(Join-Path $root 'drivers/helper/polaris-wdi.c'))+$objects+@('libwdi_rc.o','-o',(Join-Path $Destination 'polaris-wdi.exe'),'-static','-lsetupapi','-lole32','-lntdll','-lcomctl32','-lversion','-lshell32','-ladvapi32','-lcrypt32','-luser32'))
} finally {Pop-Location}
Run-Native (Join-Path $Destination 'polaris-wdi.exe') @('--check')
# Sources and license accompany the helper; no Microsoft driver binaries are copied.
Run-Native 'git' @('-C',$src,'archive','--format=zip',("--output="+(Join-Path $Destination 'libwdi-source.zip')),'HEAD')
Run-Native 'git' @('-C',$source0,'archive','--format=zip',("--output="+(Join-Path $Destination 'libusb-win32-source.zip')),'HEAD')
$patch=(& git -C $src diff -- libwdi/embedder_files.h libwdi/winusb.inf.in libwdi/libusbk.inf.in libwdi/winusb.cat.in libwdi/libusbk.cat.in libwdi/libwdi.c)
if($LASTEXITCODE -ne 0){throw 'libwdi patch export failed'}
[IO.File]::WriteAllLines((Join-Path $Destination 'libwdi-modern-windows.patch'),[string[]]$patch,$utf8)
Copy-Item -LiteralPath (Join-Path $src 'COPYING') -Destination (Join-Path $Destination 'libwdi-COPYING.txt')
Copy-Item -LiteralPath (Join-Path $src 'COPYING-LGPL') -Destination (Join-Path $Destination 'libwdi-COPYING-LGPL.txt')
Copy-Item -LiteralPath (Join-Path $lib0 'installer_license.txt') -Destination (Join-Path $Destination 'libusb-win32-license.txt')
Copy-Item -LiteralPath (Join-Path $root 'drivers/helper/polaris-wdi.c') -Destination $Destination
Copy-Item -LiteralPath $PSCommandPath -Destination $Destination
foreach($name in @('LICENSE-bsd.txt','AUTHORS-libusbK.txt')){
    Invoke-WebRequest -UseBasicParsing ("https://raw.githubusercontent.com/mcuee/libusbk/bbd3aaa7650fd479ac888f33d76a46fd6aac7652/libusbK/license/"+$name) -OutFile (Join-Path $Destination ("libusbK-"+$name))
}
@'
libwdi 1.5.1, LGPL-3.0-or-later: https://github.com/pbatard/libwdi/tree/9b23b82a2dd1cbffc16d46c212f92c6bf8c0c602
libusb-win32 1.4.0.0: https://github.com/mcuee/libusb-win32/tree/6d99cb91fdf6eace83f06d5a6ce4c8b510dbca08
libusbK 3.1.0.0, BSD-3-Clause option: https://github.com/mcuee/libusbk/tree/bbd3aaa7650fd479ac888f33d76a46fd6aac7652
See the included build script, source archives, helper source and patch for rebuilding. Driver installation can create a device-specific signing certificate; the UI requires approval.
'@ | Set-Content -LiteralPath (Join-Path $Destination 'NOTICE.txt') -Encoding Ascii
