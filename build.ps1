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
# Validate the actual executable icon, not just the source ICO.
Add-Type -AssemblyName System.Drawing
$sourceIcon = New-Object System.Drawing.Icon (Join-Path $PSScriptRoot 'Assets/polaris.ico'),32,32
$exeIcon = [System.Drawing.Icon]::ExtractAssociatedIcon((Resolve-Path 'publish/PolarisFlashTool.exe').Path)
try {
  if ($null -eq $exeIcon) { throw 'Executable icon missing' }
  $sourceBitmap = $sourceIcon.ToBitmap()
  $exeBitmap = $exeIcon.ToBitmap()
  try {
    $center = $exeBitmap.GetPixel([int]($exeBitmap.Width / 2), [int]($exeBitmap.Height / 2))
    if ($center.B -le $center.R -or $center.A -eq 0) { throw 'Executable icon did not match PPB1 blue design' }
  } finally { $sourceBitmap.Dispose(); $exeBitmap.Dispose() }
} finally { $sourceIcon.Dispose(); if ($exeIcon) { $exeIcon.Dispose() } }

$reports = Join-Path $PSScriptRoot '.cache\test-reports'
New-Item -ItemType Directory -Force -Path $reports | Out-Null
$assetMode = '--asset-test'
if ($env:POLARIS_REQUIRE_FULL_ASSETS -eq '1') { $assetMode = '--full-asset-test' }
$runtimeMode = '--runtime-test'
if ($env:POLARIS_REQUIRE_FULL_ASSETS -eq '1') {
  $runtimeMode = '--full-runtime-test'
  $pluginTest = Join-Path $PSScriptRoot '.cache/plugin-test'
  New-Item -ItemType Directory -Force $pluginTest | Out-Null
  foreach ($model in @('PVCR-5004','PVCR-6001')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "donors/$model/$model-blocks.zip") -Destination $pluginTest -Force
  }
  $env:POLARIS_TEST_PLUGIN_DIR = $pluginTest
}
$env:POLARIS_UI_SCREENSHOTS = Join-Path $reports 'ui-screenshots'
$env:POLARIS_MODEL_IDENTITY_REPORT = Join-Path $reports 'model-identity.txt'
if (Test-Path -LiteralPath $env:POLARIS_MODEL_IDENTITY_REPORT) { Remove-Item -LiteralPath $env:POLARIS_MODEL_IDENTITY_REPORT }
foreach ($mode in @('--self-test','--ui-self-test',$assetMode,$runtimeMode)) {
  $report = Join-Path $reports ($mode.TrimStart('-') + '-error.txt')
  if (Test-Path -LiteralPath $report) { Remove-Item -LiteralPath $report }
  $p = Start-Process -FilePath (Resolve-Path 'publish/PolarisFlashTool.exe') -ArgumentList @($mode, ('"' + $report + '"')) -Wait -PassThru
  if ($p.ExitCode -ne 0) {
    if (Test-Path $report) { Get-Content $report }
    throw "Test failed: $mode"
  }
  Write-Host "Passed: $mode"
}
if (Test-Path -LiteralPath $env:POLARIS_MODEL_IDENTITY_REPORT) { Get-Content -LiteralPath $env:POLARIS_MODEL_IDENTITY_REPORT }
