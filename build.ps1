$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
& (Join-Path $PSScriptRoot 'prepare.ps1')
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnet) { $exe = $dotnet.Source } else { $exe = '' }
$localExe = Join-Path $PSScriptRoot '.sdk\dotnet.exe'
if (Test-Path $localExe) { $exe = $localExe }
if (-not $exe -or -not ((& $exe --list-sdks) -match '^8\.')) {
    $sdk = Join-Path $PSScriptRoot '.sdk'
    $script = Join-Path $PSScriptRoot '.cache\dotnet-install.ps1'
    Invoke-WebRequest -UseBasicParsing 'https://dot.net/v1/dotnet-install.ps1' -OutFile $script
    & $script -Channel 8.0 -Architecture x64 -InstallDir $sdk -NoPath
    $exe = Join-Path $sdk 'dotnet.exe'
    if (!(Test-Path $exe)) { throw 'SDK installation failed' }
}
& $exe publish PolarisFlashTool.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o publish
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
if (!(Test-Path 'publish\PolarisFlashTool.exe')) { throw 'EXE not found' }
