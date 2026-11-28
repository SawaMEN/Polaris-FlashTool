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
if (!$full) { Write-Host 'Repository donor archives are incomplete; publishing the diagnostic executable.' }
if ($full) { 'POLARIS_REQUIRE_FULL_ASSETS=1' | Out-File -FilePath $env:GITHUB_ENV -Encoding utf8 -Append; 'full=true' | Out-File -FilePath $env:GITHUB_OUTPUT -Encoding utf8 -Append }
else { 'full=false' | Out-File -FilePath $env:GITHUB_OUTPUT -Encoding utf8 -Append }
