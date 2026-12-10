param([Parameter(Mandatory=$true)][string]$Repository)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$catalog = Get-Content -Raw (Join-Path $root 'assets/downloads.json') | ConvertFrom-Json
$json = & gh api "repos/$Repository/releases/tags/$($catalog.tag)"
if ($LASTEXITCODE -ne 0) { throw "Could not read the $($catalog.tag) release" }
$release = ($json -join "`n") | ConvertFrom-Json
if ($release.draft) { throw 'The data release must be published before the Windows release.' }

foreach ($item in @($catalog.donors) + @($catalog.service)) {
    $entries = @($release.assets | Where-Object { $_.name -ceq $item.name })
    if ($entries.Count -ne 1 -or $entries[0].state -ne 'uploaded' -or $entries[0].size -ne $item.bytes -or
        $entries[0].digest -ine "sha256:$($item.sha256)") {
        throw "Publish the exact file $($item.name) in $($catalog.tag) using the SHA-256 from assets/downloads.json."
    }
    Write-Host "Verified release asset $($item.name)"
}
