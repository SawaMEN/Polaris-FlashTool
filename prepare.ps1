$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$cache = Join-Path $PSScriptRoot '.cache'
$stage = Join-Path $cache 'payload-stage'
New-Item -ItemType Directory -Force $cache | Out-Null
function Fetch([string]$url,[string]$name,[string]$sha) {
    $dest = Join-Path $cache $name
    if ((Test-Path $dest) -and $sha -and (Get-FileHash $dest -Algorithm SHA256).Hash -eq $sha) { return $dest }
    $tmp = "$dest.download"
    try {
        Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $tmp
        $actual = (Get-FileHash $tmp -Algorithm SHA256).Hash
        if ($sha -and $actual -ne $sha) { throw "SHA256 mismatch for $name : $actual" }
        Write-Host "SHA256 $name : $actual"
        Move-Item -Force $tmp $dest
    } finally { if(Test-Path $tmp) { Remove-Item $tmp -Force } }
    return $dest
}
$base = 'https://raw.githubusercontent.com/ArmSoM/rockchip-tools/main/downloads'
$tool = Fetch "$base/upgrade-tool/upgrade_tool_v2.46.zip" 'upgrade_tool_v2.46.zip' 'de1dc7ce00ed5cfdaa0432f1c7e3efaf096e5dbb7e0ad851345739f6342c06dc'
$driver = Fetch "$base/driver-assistant/DriverAssitant_v5.13.zip" 'DriverAssitant_v5.13.zip' 'b2cabce5ab23551d8649c1201ef741fd73c8326044b78edac5439f013f034ff9'
$loaderName = 'rk3308_loader_ddr589MHz_uart0_m0_v2.06.136sd.bin'
$loader = Fetch "https://dl.radxa.com/rockpis/images/loader/$loaderName" $loaderName ''
if ((Get-Item $loader).Length -lt 275000 -or (Get-Item $loader).Length -gt 285000) { throw 'Unexpected RK3308 loader length' }
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory $stage | Out-Null
Expand-Archive -LiteralPath $tool -DestinationPath (Join-Path $stage 'tool')
Expand-Archive -LiteralPath $driver -DestinationPath (Join-Path $stage 'driver')
Copy-Item $loader (Join-Path $stage 'loader.bin')
if (@(Get-ChildItem (Join-Path $stage 'tool') -Filter upgrade_tool.exe -Recurse -File).Count -ne 1) { throw 'Expected one upgrade_tool.exe' }
if (@(Get-ChildItem (Join-Path $stage 'driver') -Filter DriverInstall.exe -Recurse -File).Count -ne 1) { throw 'Expected one DriverInstall.exe' }
# Only a reviewed firmware package committed by the maintainer is embedded.
$firmware = Join-Path $PSScriptRoot 'firmware'
if (Test-Path (Join-Path $firmware 'manifest.json')) {
    Copy-Item -LiteralPath $firmware -Destination (Join-Path $stage 'firmware') -Recurse
}
$payload = Join-Path $PSScriptRoot 'payload.zip'
if (Test-Path $payload) { Remove-Item $payload -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $payload)
