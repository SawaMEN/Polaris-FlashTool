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
if ($env:POLARIS_REQUIRE_FULL_ASSETS -eq '1') {
    $assetSpec = Get-Content -Raw (Join-Path $PSScriptRoot 'assets/bundle.json') | ConvertFrom-Json
    foreach ($item in $assetSpec.files) {
        $asset = Join-Path $PSScriptRoot $item.path
        if (!(Test-Path -LiteralPath $asset) -or (Get-Item -LiteralPath $asset).Length -ne $item.bytes -or (Get-FileHash -LiteralPath $asset -Algorithm SHA256).Hash -ne $item.sha256) { throw "Full build requires verified asset: $($item.path)" }
    }
}
$base = 'https://raw.githubusercontent.com/ArmSoM/rockchip-tools/main/downloads'
$tool = Fetch "$base/upgrade-tool/upgrade_tool_v2.46.zip" 'upgrade_tool_v2.46.zip' 'de1dc7ce00ed5cfdaa0432f1c7e3efaf096e5dbb7e0ad851345739f6342c06dc'
# Prefer the maintainer's exact ZIP. Fall back to the previously built 5.13 package.
$localDriver = Join-Path $PSScriptRoot 'drivers/driver.zip'
if (Test-Path -LiteralPath $localDriver) {
    if ((Get-Item -LiteralPath $localDriver).Length -ne 9818623 -or
        (Get-FileHash -LiteralPath $localDriver -Algorithm SHA256).Hash -ne '0d55274b33d41f08dde050091663e52cf9ba858353febc0c590a9eb71fcb2334') { throw 'User driver.zip hash/size mismatch' }
    $driver = $localDriver
    $driverSource = 'user-supplied archive'
    $driverVersion = '5.14'
} else {
    $driver = Fetch "$base/driver-assistant/DriverAssitant_v5.13.zip" 'DriverAssitant_v5.13.zip' 'b2cabce5ab23551d8649c1201ef741fd73c8326044b78edac5439f013f034ff9'
    $driverSource = 'pinned previously built 5.13 package (user 5.14 not present)'
    $driverVersion = '5.13'
}
$driverSha = (Get-FileHash -LiteralPath $driver -Algorithm SHA256).Hash
Write-Host "Driver source: $driverSource; SHA256: $driverSha"
# Use the exact user-supplied bytes, locally if present, otherwise from Radxa.
$loaderSpecs = (Get-Content -Raw (Join-Path $PSScriptRoot 'loaders/catalog.json') | ConvertFrom-Json).loaders
$loaderFiles = @{}
foreach ($spec in $loaderSpecs) {
    $local = Join-Path (Join-Path $PSScriptRoot 'loaders') $spec.file
    if (Test-Path -LiteralPath $local) { $file = $local }
    else { $file = Fetch "https://dl.radxa.com/rockpis/images/loader/$($spec.file)" $spec.file $spec.sha256 }
    if ((Get-Item -LiteralPath $file).Length -ne $spec.bytes -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $spec.sha256) { throw "Loader hash/size mismatch: $($spec.file)" }
    $loaderFiles[$spec.file] = $file
}
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory $stage | Out-Null
Expand-Archive -LiteralPath $tool -DestinationPath (Join-Path $stage 'tool')
Expand-Archive -LiteralPath $driver -DestinationPath (Join-Path $stage 'driver')
$infs = @(Get-ChildItem (Join-Path $stage 'driver') -Filter rockusb.inf -Recurse -File)
if ($infs.Count -eq 0) { throw 'No Rockusb INF in driver package' }
if ($driverVersion -eq '5.14') {
    $matching = @($infs | Where-Object {
        $content = Get-Content -Raw -LiteralPath $_.FullName
        $content -match '(?im)^\s*DriverVer\s*=.*,\s*5\.14\.0000\.0\s*$' -and
            $content -match '(?i)USB\\VID_2207&PID_330E' -and
            (Test-Path (Join-Path $_.DirectoryName 'rockusb.cat')) -and
            (Test-Path (Join-Path $_.DirectoryName 'rockusb.sys'))
    })
    if ($matching.Count -eq 0) { throw 'User driver 5.14 / RK3308 verification failed' }
}
$driverExe = @(Get-ChildItem (Join-Path $stage 'driver') -Filter DriverInstall.exe -Recurse -File)
if ($driverExe.Count -ne 1) { throw 'Expected one DriverInstall.exe' }
@{version=$driverVersion; source=$driverSource; archiveSha256=$driverSha; installerSha256=(Get-FileHash -LiteralPath $driverExe[0].FullName -Algorithm SHA256).Hash} | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $stage 'driver-info.json')
$loaderStage = Join-Path $stage 'loaders'
New-Item -ItemType Directory -Force $loaderStage | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'loaders/catalog.json') $loaderStage
foreach ($spec in $loaderSpecs) { Copy-Item -LiteralPath $loaderFiles[$spec.file] -Destination (Join-Path $loaderStage $spec.file) }
if (@(Get-ChildItem (Join-Path $stage 'tool') -Filter upgrade_tool.exe -Recurse -File).Count -ne 1) { throw 'Expected one upgrade_tool.exe' }
if (@(Get-ChildItem (Join-Path $stage 'driver') -Filter DriverInstall.exe -Recurse -File).Count -ne 1) { throw 'Expected one DriverInstall.exe' }
# Model-specific reviewed recovery packages; never copy a donor as firmware.
$firmware = Join-Path $PSScriptRoot 'firmware'
foreach ($model in @('PVCR-5003','PVCR-5004','PVCR-6001')) {
    $source = Join-Path $firmware $model
    if (Test-Path (Join-Path $source 'manifest.json')) {
        $target = Join-Path (Join-Path $stage 'firmware') $model
        New-Item -ItemType Directory -Force $target | Out-Null
        Copy-Item (Join-Path $source '*') $target -Recurse
    }
}
$specs = @(
    @{Model='PVCR-6001'; Bytes=145897161; Sha='27f458f7a7b768c1af9c6485d61563ea04bc64be776086d437d13194c20c6a96'},
    @{Model='PVCR-5004'; Bytes=96882902; Sha='bcacdd46acdc1ec76b88165cb4bf47633ffd440c5a7f51b4acdc0810bd475bdf'}
)
foreach ($spec in $specs) {
    $source = Join-Path (Join-Path $PSScriptRoot 'donors') $spec.Model
    $target = Join-Path (Join-Path $stage 'donors') $spec.Model
    New-Item -ItemType Directory -Force $target | Out-Null
    Copy-Item (Join-Path $source 'catalog.json') $target
    $archive = Join-Path $source ($spec.Model+'-blocks.zip')
    if (Test-Path -LiteralPath $archive) {
        if ((Get-Item -LiteralPath $archive).Length -ne $spec.Bytes -or (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $spec.Sha) { throw "Donor archive hash/size mismatch: $($spec.Model)" }
        Copy-Item -LiteralPath $archive -Destination $target
    } else { Write-Host "Donor archive absent: $($spec.Model); catalog only" }
}
$payload = Join-Path $PSScriptRoot 'payload.zip'
if (Test-Path $payload) { Remove-Item $payload -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $payload)
