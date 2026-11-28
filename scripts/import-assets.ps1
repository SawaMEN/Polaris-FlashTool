param([Parameter(Mandatory=$true)][string]$Bundle)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$spec = Get-Content -Raw (Join-Path $root 'assets/bundle.json') | ConvertFrom-Json
$bundlePath = (Resolve-Path -LiteralPath $Bundle).Path
if ((Get-Item -LiteralPath $bundlePath).Length -ne $spec.bytes -or (Get-FileHash -LiteralPath $bundlePath -Algorithm SHA256).Hash -ne $spec.sha256) { throw 'Source asset bundle hash/size mismatch' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($bundlePath)
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('Polaris-assets-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    # Extract only the pinned images and loaders. Ignore the legacy driver ZIP in the source bundle.
    foreach ($item in $spec.files) {
        $entry = @($zip.Entries | Where-Object { $_.FullName -ceq $item.path })
        if ($entry.Count -ne 1 -or $entry[0].Length -ne $item.bytes) { throw "Invalid asset entry: $($item.path)" }
        $out = Join-Path $tmp ([IO.Path]::GetFileName($item.path))
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry[0],$out,$false)
        if ((Get-FileHash -LiteralPath $out -Algorithm SHA256).Hash -ne $item.sha256) { throw "Asset hash mismatch: $($item.path)" }
        $target = Join-Path $root $item.path
        if ((Test-Path -LiteralPath $target) -and (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $item.sha256) { throw "Refusing to overwrite a different existing asset: $($item.path)" }
    }
    foreach ($item in $spec.files) {
        $target = Join-Path $root $item.path
        New-Item -ItemType Directory -Force (Split-Path -Parent $target) | Out-Null
        if (!(Test-Path -LiteralPath $target)) { Copy-Item -LiteralPath (Join-Path $tmp ([IO.Path]::GetFileName($item.path))) -Destination $target }
        Write-Host "Verified: $($item.path)"
    }
} finally { $zip.Dispose(); Remove-Item -LiteralPath $tmp -Recurse -Force }
