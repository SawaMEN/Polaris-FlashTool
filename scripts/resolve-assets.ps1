$ErrorActionPreference = 'Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
$spec = Get-Content -Raw 'assets/bundle.json' | ConvertFrom-Json
function Assert-LocalAssets {
    foreach ($item in $spec.files) {
        if (!(Test-Path -LiteralPath $item.path)) { return $false }
        if ((Get-Item -LiteralPath $item.path).Length -ne $item.bytes -or (Get-FileHash -LiteralPath $item.path -Algorithm SHA256).Hash -ne $item.sha256) { throw "Local asset hash/size mismatch: $($item.path)" }
    }
    return $true
}
$full = Assert-LocalAssets
if (!$full) {
    # List via authenticated API, including private repositories. API failure is
    # not treated as missing assets. Do not fall back after a bad bundle.
    $tags = @(gh api --paginate "repos/$env:GITHUB_REPOSITORY/releases?per_page=100" --jq '.[] | select(.draft == false) | .tag_name')
    if ($LASTEXITCODE -ne 0) { throw 'Cannot list source asset releases' }
    if ($tags -contains $spec.tag) {
        $dir = Join-Path $env:RUNNER_TEMP ('Polaris-source-assets-'+[Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $dir | Out-Null
        try {
            gh release download $spec.tag --repo $env:GITHUB_REPOSITORY --pattern $spec.name --dir $dir
            if ($LASTEXITCODE -ne 0) { throw 'Source release exists but bundle is unavailable' }
            & "$PSScriptRoot/import-assets.ps1" -Bundle (Join-Path $dir $spec.name)
            $full = Assert-LocalAssets
            if (!$full) { throw 'Incomplete source assets after import' }
        } finally { Remove-Item -LiteralPath $dir -Recurse -Force }
    } else { Write-Host 'Source assets release is absent; building the driver-enabled executable without donor archives.' }
}
if ($full) { 'POLARIS_REQUIRE_FULL_ASSETS=1' | Out-File -FilePath $env:GITHUB_ENV -Encoding utf8 -Append; 'full=true' | Out-File -FilePath $env:GITHUB_OUTPUT -Encoding utf8 -Append }
else { 'full=false' | Out-File -FilePath $env:GITHUB_OUTPUT -Encoding utf8 -Append }
