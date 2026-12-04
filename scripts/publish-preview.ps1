param([switch]$ValidateOnly)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$commit = git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-f]{40}$') { throw 'Cannot resolve build commit' }

$exe = Get-Item -LiteralPath (Join-Path $root 'publish/PolarisFlashTool.exe')
$version = $exe.VersionInfo.ProductVersion
if (!$version -or $exe.Length -le 0) { throw 'Invalid executable metadata' }
$hash = (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Host "PolarisFlashTool.exe $version ($($exe.Length) bytes) SHA-256 $hash"
if ($ValidateOnly) { return }

function Invoke-GitHubCli {
    $result = & gh @args
    if ($LASTEXITCODE -ne 0) { throw "GitHub CLI failed ($LASTEXITCODE)" }
    $result
}
$repo = $env:GITHUB_REPOSITORY
$current = Invoke-GitHubCli api "repos/$repo/git/ref/heads/main" --jq '.object.sha'
if ($current -ne $commit) {
    Write-Host 'Main advanced; skipping outdated preview publication.'
    return
}

$tag = 'windows-full-preview'
$title = 'Polaris Flash Tool — Windows x64 (один EXE)'
$assets = 'Встроены драйвер Rockusb, Rockchip Upgrade Tool и RAM Loader. Большие донорские архивы вынесены в отдельный релиз data-plugins; программа предлагает скачать их по необходимости.'
$forumPath = Join-Path $root 'loaders/rk3308_loader_v2.11.143.bin'
if (Test-Path -LiteralPath $forumPath -PathType Leaf) { $assets += ' Также встроен экспериментальный RAM Loader 2.11.143 (UART2 со слов автора).' }
else { $assets += ' Loader 2.11.143 автоматически распознаётся рядом с EXE; в этой сборке он не встроен.' }
$notes = @"
Версия: $version

Скачайте PolarisFlashTool.exe и запустите. Драйвер Rockusb 5.14 устанавливается кнопкой «Установить драйвер». $assets

Тестовая версия. Аппаратная совместимость и восстановление ещё не подтверждены. Проверенные оригинальные пакеты восстановления PVCR 5001 и 5003 отсутствуют.

SHA-256: $hash

Коммит: $commit
"@
$notesFile = Join-Path $env:RUNNER_TEMP 'polaris-preview-notes.md'
Set-Content -LiteralPath $notesFile -Encoding UTF8 -Value $notes
$tags = @(Invoke-GitHubCli api --paginate "repos/$repo/releases?per_page=100" --jq '.[].tag_name')

# Publish independent, verified data assets before publishing the new executable.
$pluginTag = 'data-plugins'
$pluginSpec = (Get-Content -Raw (Join-Path $root 'assets/bundle.json') | ConvertFrom-Json).files | Where-Object { $_.path -like 'donors/*' }
$pluginFiles = @()
foreach ($item in $pluginSpec) {
    $file = Get-Item -LiteralPath (Join-Path $root $item.path)
    if ($file.Length -ne $item.bytes -or (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne $item.sha256) { throw "Invalid plugin: $($item.path)" }
    $pluginFiles += $file
}
if ($pluginFiles.Count -ne 2) { throw 'Expected two data plugins' }
if ($tags -notcontains $pluginTag) {
    Invoke-GitHubCli release create $pluginTag --repo $repo --target $commit --title 'Polaris Flash Tool — плагины данных' --notes 'Донорские ZIP для анализа и сравнения, не готовые прошивки. Поместите ZIP в plugins рядом с EXE. Программа проверяет SHA-256.' --prerelease --latest=false
}
$pluginRelease = ((Invoke-GitHubCli release view $pluginTag --repo $repo --json 'assets') -join "`n") | ConvertFrom-Json
foreach ($file in $pluginFiles) {
    $hashExpected = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $remote = @(Invoke-GitHubCli api "repos/$repo/releases/tags/$pluginTag" --jq ".assets[] | select(.name == `"$($file.Name)`") | .digest")
    if ($remote.Count -ne 1 -or $remote[0] -ne "sha256:$hashExpected") {
        Invoke-GitHubCli release upload $pluginTag $file.FullName --repo $repo --clobber
    }
}
$pluginRelease = ((Invoke-GitHubCli release view $pluginTag --repo $repo --json 'assets') -join "`n") | ConvertFrom-Json
foreach ($file in $pluginFiles) {
    if (@($pluginRelease.assets | Where-Object { $_.name -ceq $file.Name -and $_.size -eq $file.Length -and $_.state -eq 'uploaded' }).Count -ne 1) { throw "Plugin upload verification failed: $($file.Name)" }
}

if ($tags -contains $tag) {
    Invoke-GitHubCli release upload $tag $exe.FullName --repo $repo --clobber
    Invoke-GitHubCli release edit $tag --repo $repo --title $title --notes-file $notesFile --prerelease --latest=false
} else {
    Invoke-GitHubCli release create $tag $exe.FullName --repo $repo --target $commit --title $title --notes-file $notesFile --prerelease --latest=false
}

$release = ((Invoke-GitHubCli release view $tag --repo $repo --json 'url,assets') -join "`n") | ConvertFrom-Json
$uploaded = @($release.assets | Where-Object { $_.name -ceq $exe.Name -and $_.size -eq $exe.Length -and $_.state -eq 'uploaded' })
if ($uploaded.Count -ne 1) { throw 'Uploaded executable verification failed' }
$legacy = @(
    'build-info.json', 'SHA256SUMS.txt', 'COMPONENT-SHA256SUMS.txt', 'DriverAssistant-5.14.zip',
    'DriverAssitant_v5.13.zip', 'PVCR-5004-blocks.zip', 'PVCR-6001-blocks.zip',
    'rk3308_loader_ddr589MHz_uart0_m0_v2.06.136sd.bin',
    'rk3308_loader_uart0_m0_emmc_port_support_sd_20190717.bin', 'upgrade_tool_v2.46.zip'
)
foreach ($asset in $release.assets) {
    if ($legacy -ccontains $asset.name) {
        Invoke-GitHubCli release delete-asset $tag $asset.name --repo $repo --yes
    }
}
$final = ((Invoke-GitHubCli release view $tag --repo $repo --json 'url,assets') -join "`n") | ConvertFrom-Json
if (@($final.assets).Count -ne 1 -or $final.assets[0].name -cne $exe.Name) {
    throw 'Preview download list does not match the expected executable'
}
Write-Host $final.url
