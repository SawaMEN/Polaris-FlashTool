param([Parameter(Mandatory=$true)][string]$Bundle)
$ErrorActionPreference='Stop'
$repo='SawaMEN/Polaris-FlashTool'
$spec=Get-Content -Raw (Join-Path (Split-Path -Parent $PSScriptRoot) 'assets/bundle.json') | ConvertFrom-Json
$path=(Resolve-Path -LiteralPath $Bundle).Path
if((Split-Path -Leaf $path) -cne $spec.name -or (Get-Item -LiteralPath $path).Length -ne $spec.bytes -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $spec.sha256){throw 'Wrong bundle filename, length or SHA256.'}
if(!(Get-Command gh -ErrorAction SilentlyContinue)){throw 'GitHub CLI required: winget install --id GitHub.cli'}
gh auth status
if($LASTEXITCODE -ne 0){throw 'Run gh auth login first.'}
$answer=Read-Host 'Confirm you reviewed redistribution rights and donor personal data. Upload to private repo? Type UPLOAD'
if($answer -cne 'UPLOAD'){return}
$tags=@(gh api --paginate "repos/$repo/releases?per_page=100" --jq '.[].tag_name')
if($LASTEXITCODE -ne 0){throw 'Cannot list releases.'}
if($tags -contains $spec.tag){
    gh release upload $spec.tag $path --repo $repo
    if($LASTEXITCODE -ne 0){throw 'Upload failed; no existing asset was overwritten.'}
    gh workflow run windows.yml --repo $repo --ref main
    if($LASTEXITCODE -ne 0){throw 'Asset uploaded, but manual workflow dispatch failed.'}
}else{
    gh release create $spec.tag $path --repo $repo --target main --title 'Source assets' --notes 'Unverified donor images; not approved recovery packages.' --prerelease --latest=false
    if($LASTEXITCODE -ne 0){throw 'Release upload failed.'}
}
gh release view $spec.tag --repo $repo --json url,assets
if($LASTEXITCODE -ne 0){throw 'Could not verify release.'}
