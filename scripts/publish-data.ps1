param([Parameter(Mandatory=$true)][string]$Repository)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$catalog = Get-Content -Raw (Join-Path $root 'assets/downloads.json') | ConvertFrom-Json

function Invoke-DataGitHub {
    $result = & gh @args
    if ($LASTEXITCODE -ne 0) { throw "GitHub CLI failed ($LASTEXITCODE)" }
    $result
}
function Read-DataRelease {
    ((Invoke-DataGitHub api "repos/$Repository/releases/tags/$($catalog.tag)") -join "`n") | ConvertFrom-Json
}
function Test-PublishedAsset($release, $item) {
    $entries = @($release.assets | Where-Object { $_.name -ceq $item.name })
    if ($entries.Count -eq 0) { return $false }
    if ($entries.Count -ne 1 -or $entries[0].state -ne 'uploaded' -or $entries[0].size -ne $item.bytes -or
        $entries[0].digest -ine "sha256:$($item.sha256)") {
        throw "Published asset differs from the catalog: $($item.name)"
    }
    return $true
}
function Assert-FileDigest($item, [string]$path) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf) -or
        (Get-Item -LiteralPath $path).Length -ne $item.bytes -or
        (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ine $item.sha256) {
        throw "Asset size or SHA-256 differs from the catalog: $($item.name)"
    }
}

$release = Read-DataRelease
foreach ($donor in $catalog.donors) {
    if (!(Test-PublishedAsset $release $donor)) { throw "Missing published donor archive: $($donor.name)" }
}
$missing = @($catalog.service | Where-Object { !(Test-PublishedAsset $release $_) })
if ($missing.Count -eq 0) {
    Write-Host 'All optional data assets already match the catalog.'
    return
}

# Restore only the pinned OEM IMG files from the owner's previously published archive.
# No archive path is used as a destination, and no raw device data is exported.
$sourceSpec = Get-Content -Raw (Join-Path $root 'research/pvcr5004-2026-12-08/release-parts.json') | ConvertFrom-Json
$work = Join-Path $env:RUNNER_TEMP ('polaris-service-assets-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    Invoke-DataGitHub release download $sourceSpec.release_tag --repo $Repository --pattern 'Polaris-Research.zip.*' --dir $work
    $archive = Join-Path $work 'source.zip'
    $combined = [IO.File]::Open($archive, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        foreach ($part in $sourceSpec.parts) {
            $path = Join-Path $work $part.name
            Assert-FileDigest $part $path
            $inputStream = [IO.File]::OpenRead($path)
            try { $inputStream.CopyTo($combined) } finally { $inputStream.Dispose() }
        }
    } finally { $combined.Dispose() }
    Assert-FileDigest @{name='source.zip'; bytes=$sourceSpec.archive_bytes; sha256=$sourceSpec.archive_sha256} $archive

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        foreach ($item in $missing) {
            $entry = @($zip.Entries | Where-Object { $_.Name -ceq $item.name })
            if ($entry.Count -ne 1 -or $entry[0].Length -ne $item.bytes) { throw "Exact service file unavailable: $($item.name)" }
            $path = Join-Path $work $item.name
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry[0], $path, $false)
            Assert-FileDigest $item $path
        }
    } finally { $zip.Dispose() }
    foreach ($item in $missing) {
        Invoke-DataGitHub release upload $catalog.tag (Join-Path $work $item.name) --repo $Repository
    }
    for ($attempt=0; $attempt -lt 3; $attempt++) {
        try {
            $release = Read-DataRelease
            foreach ($item in @($catalog.donors) + @($catalog.service)) {
                if (!(Test-PublishedAsset $release $item)) { throw "Missing release asset after upload: $($item.name)" }
            }
            break
        } catch {
            if ($attempt -eq 2) { throw }
            Start-Sleep -Seconds 3
        }
    }
    Invoke-DataGitHub release edit $catalog.tag --repo $Repository --title 'Polaris Flash Tool — загружаемые данные' --prerelease --latest=false --notes 'Донорские ZIP и сервисные IMG для Polaris Flash Tool. Программа скачивает нужный файл при первом обращении, проверяет размер и SHA-256 и сохраняет локальную копию. Сервисные IMG предназначены для совместимых моделей по каталогу.'
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force
}
