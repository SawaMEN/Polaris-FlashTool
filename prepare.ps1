$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$cache = Join-Path $PSScriptRoot '.cache'
$stage = Join-Path $cache 'payload-stage'
New-Item -ItemType Directory -Force $cache | Out-Null
if ($env:POLARIS_REQUIRE_FULL_ASSETS -eq '1') {
    $assetSpec = Get-Content -Raw (Join-Path $PSScriptRoot 'assets/bundle.json') | ConvertFrom-Json
    foreach ($item in $assetSpec.files) {
        $asset = Join-Path $PSScriptRoot $item.path
        if (!(Test-Path -LiteralPath $asset) -or (Get-Item -LiteralPath $asset).Length -ne $item.bytes -or (Get-FileHash -LiteralPath $asset -Algorithm SHA256).Hash -ne $item.sha256) { throw "Full build requires verified asset: $($item.path)" }
    }
}
$loaderSpecs = (Get-Content -Raw (Join-Path $PSScriptRoot 'loaders/catalog.json') | ConvertFrom-Json).loaders
$loaderFiles = @{}
foreach ($spec in $loaderSpecs) {
    $file = Join-Path (Join-Path $PSScriptRoot 'loaders') $spec.file
    if (!(Test-Path -LiteralPath $file -PathType Leaf) -and $spec.optional -eq $true -and $env:POLARIS_REQUIRE_FORUM_LOADER -ne '1') {
        Write-Host "Optional RAM Loader not supplied: $($spec.file)"
        continue
    }
    if (!(Test-Path -LiteralPath $file -PathType Leaf) -or (Get-Item -LiteralPath $file).Length -ne $spec.bytes -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $spec.sha256) {
        throw "Missing or invalid repository loader: $($spec.file)"
    }
    $loaderFiles[$spec.file] = $file
}
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory $stage | Out-Null
$toolStage = Join-Path $stage 'tool'
New-Item -ItemType Directory $toolStage | Out-Null
$toolSpec = Get-Content -Raw (Join-Path $PSScriptRoot 'tools/rockchip/catalog.json') | ConvertFrom-Json
foreach ($item in $toolSpec.files) {
    $source = Join-Path (Join-Path $PSScriptRoot 'tools/rockchip') $item.file
    if (!(Test-Path -LiteralPath $source -PathType Leaf) -or (Get-Item -LiteralPath $source).Length -ne $item.bytes -or (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $item.sha256) {
        throw "Missing or invalid repository CLI file: $($item.file)"
    }
    Copy-Item -LiteralPath $source -Destination $toolStage
}
$driverSpec = Get-Content -Raw (Join-Path $PSScriptRoot 'drivers/catalog.json') | ConvertFrom-Json
$driverSource = Join-Path $PSScriptRoot 'drivers/rockusb-x64'
$driverStage = Join-Path $stage 'driver'
New-Item -ItemType Directory $driverStage | Out-Null
foreach ($item in $driverSpec.files) {
    $source = Join-Path $driverSource $item.name
    if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $item.sha256) { throw "Rockusb file hash mismatch: $($item.name)" }
    Copy-Item -LiteralPath $source -Destination $driverStage
}
$inf = Get-Content -Raw -LiteralPath (Join-Path $driverStage 'rockusb.inf')
$versionPattern = [Regex]::Escape($driverSpec.version)
if ($inf -notmatch "(?im)^\s*DriverVer\s*=.*,\s*$versionPattern\s*$" -or $inf -notmatch '(?i)USB\\VID_2207&PID_330E\b') {
    throw 'Rockusb INF version or RK3308 hardware ID mismatch'
}
$loaderStage = Join-Path $stage 'loaders'
New-Item -ItemType Directory -Force $loaderStage | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'loaders/catalog.json') $loaderStage
foreach ($spec in $loaderSpecs) { if ($loaderFiles.ContainsKey($spec.file)) { Copy-Item -LiteralPath $loaderFiles[$spec.file] -Destination (Join-Path $loaderStage $spec.file) } }
if (@(Get-ChildItem (Join-Path $stage 'tool') -Filter upgrade_tool.exe -Recurse -File).Count -ne 1) { throw 'Expected one upgrade_tool.exe' }
 # Recovery packages require a separate reviewed distribution design. No large images in EXE.
$firmware = Join-Path $PSScriptRoot 'firmware'
# Prevent silently embedding future recovery images.
if (Test-Path $firmware) {
    $recovery = @(Get-ChildItem $firmware -Filter manifest.json -Recurse -File)
    if ($recovery.Count -gt 0) { throw 'Recovery packages require an external reviewed distribution; do not embed them.' }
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
    # Donor ZIPs are never embedded. Only their small trusted catalogs are included.
    Write-Host "External donor plugin: $($spec.Model)"
}
# Independent libusb Windows transport: official pinned unmodified distribution.
$libArchive = Join-Path $cache 'libusb-1.0.29.7z'
$libHash = '964a38152ca9a104cd00ec8d2f0617b89cd814f9b635e29763c68563d951521d'
if (!(Test-Path -LiteralPath $libArchive) -or (Get-FileHash -LiteralPath $libArchive -Algorithm SHA256).Hash -ne $libHash) {
    Invoke-WebRequest -UseBasicParsing 'https://github.com/libusb/libusb/releases/download/v1.0.29/libusb-1.0.29.7z' -OutFile $libArchive
}
if ((Get-Item -LiteralPath $libArchive).Length -ne 4908465 -or (Get-FileHash -LiteralPath $libArchive -Algorithm SHA256).Hash -ne $libHash) { throw 'libusb archive integrity mismatch' }
$seven = Get-Command 7z.exe -ErrorAction SilentlyContinue
$sevenPath = if ($seven) { $seven.Source } else { Join-Path $env:ProgramFiles '7-Zip\7z.exe' }
if (!(Test-Path -LiteralPath $sevenPath)) { throw '7-Zip is required to build the libusb component.' }
$libExtract = Join-Path $cache 'libusb-1.0.29'
if (Test-Path $libExtract) { Remove-Item $libExtract -Recurse -Force }
& $sevenPath x -y "-o$libExtract" $libArchive | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'libusb extraction failed' }
$dlls = @(Get-ChildItem -LiteralPath $libExtract -Recurse -File -Filter 'libusb-1.0.dll' | Where-Object { $_.FullName -match '(?i)[\\/]MinGW64[\\/]dll[\\/]' -and $_.FullName -notmatch '(?i)arm64|aarch64' } | Sort-Object FullName)
if ($dlls.Count -eq 0) { throw 'Expected x64 MinGW libusb DLL in official archive' }
$libStage = Join-Path $stage 'libusb'
New-Item -ItemType Directory -Force $libStage | Out-Null
Copy-Item -LiteralPath $dlls[0].FullName -Destination (Join-Path $libStage 'libusb-1.0.dll')
# LGPL license from pinned source archive, not an arbitrary unverified text.
$sourceArchive = Join-Path $cache 'libusb-1.0.29.tar.bz2'
$sourceHash = '5977fc950f8d1395ccea9bd48c06b3f808fd3c2c961b44b0c2e6e29fc3a70a85'
if (!(Test-Path -LiteralPath $sourceArchive) -or (Get-FileHash -LiteralPath $sourceArchive -Algorithm SHA256).Hash -ne $sourceHash) {
    Invoke-WebRequest -UseBasicParsing 'https://github.com/libusb/libusb/releases/download/v1.0.29/libusb-1.0.29.tar.bz2' -OutFile $sourceArchive
}
if ((Get-FileHash -LiteralPath $sourceArchive -Algorithm SHA256).Hash -ne $sourceHash) { throw 'libusb source integrity mismatch' }
$sourceExtract = Join-Path $cache 'libusb-source'
New-Item -ItemType Directory -Force $sourceExtract | Out-Null
& tar.exe -xf $sourceArchive -C $sourceExtract 'libusb-1.0.29/COPYING'
if ($LASTEXITCODE -ne 0) { throw 'libusb license extraction failed' }
Copy-Item -LiteralPath (Join-Path $sourceExtract 'libusb-1.0.29/COPYING') -Destination (Join-Path $libStage 'COPYING.txt')
'libusb 1.0.29; unmodified upstream x64 DLL; LGPL-2.1-or-later; source: https://github.com/libusb/libusb/releases/tag/v1.0.29' | Set-Content -LiteralPath (Join-Path $libStage 'NOTICE.txt')
& (Join-Path $PSScriptRoot 'scripts/build-usb-driver-helper.ps1') -Destination (Join-Path $stage 'driver-helper')
$payload = Join-Path $PSScriptRoot 'payload.zip'
if (Test-Path $payload) { Remove-Item $payload -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $payload, [IO.Compression.CompressionLevel]::Optimal, $false)
