param([switch]$ValidateOnly)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$commit = git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-f]{40}$') { throw 'Cannot resolve build commit' }

$exe = Get-Item -LiteralPath (Join-Path $root 'publish/PolarisFlashTool.exe')
$version = $exe.VersionInfo.ProductVersion
if (!$version -or $exe.Length -le 0 -or $version -notmatch ('^[0-9]+\.[0-9]+\.[0-9]+\+'+$commit+'
$hash = (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Host "PolarisFlashTool.exe $version ($($exe.Length) bytes) SHA-256 $hash"
# A pure decision function; no remote writes or local ZIP access for unchanged assets.
function Get-PluginDecision($item, [object[]]$remote) {
    if ($remote.Count -eq 0) { return 'create' }
    if ($remote.Count -ne 1 -or $remote[0].state -ne 'uploaded' -or
        $remote[0].digest -notmatch '^sha256:[0-9a-fA-F]{64}$') { return 'unknown' }
    $expected = "sha256:$($item.sha256)"
    if ($remote[0].digest -ieq $expected) {
        if ($remote[0].size -eq $item.bytes) { return 'reuse' }
        return 'unknown'
    }
    return 'replace'
}
function Test-PluginDecision {
    $sha = 'a' * 64
    $spec = @{bytes=100;sha256=$sha}
    $same = @{state='uploaded';size=100;digest="sha256:$sha"}
    $changed = @{state='uploaded';size=100;digest=('sha256:' + ('b' * 64))}
    $missingDigest = @{state='uploaded';size=100;digest=$null}
    $wrongSize = @{state='uploaded';size=99;digest="sha256:$sha"}
    if ((Get-PluginDecision $spec @()) -ne 'create' -or
        (Get-PluginDecision $spec @($same)) -ne 'reuse' -or
        (Get-PluginDecision $spec @($changed)) -ne 'replace' -or
        (Get-PluginDecision $spec @($missingDigest)) -ne 'unknown' -or
        (Get-PluginDecision $spec @($wrongSize)) -ne 'unknown' -or
        (Get-PluginDecision $spec @($same,$same)) -ne 'unknown') { throw 'Plugin publication policy regression' }
    Write-Host 'Plugin publication policy tests passed.'
}
Test-PluginDecision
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

Тестовая версия. Запуск донорской прошивки 6001 на одном PVCR 5001 подтверждён; полное чтение и совместимость всех функций не доказаны. Проверенных заводских пакетов восстановления пока нет.

SHA-256: $hash

Коммит: $commit
"@
$notesFile = Join-Path $env:RUNNER_TEMP 'polaris-preview-notes.md'
Set-Content -LiteralPath $notesFile -Encoding UTF8 -Value $notes
$tags = @(Invoke-GitHubCli api --paginate "repos/$repo/releases?per_page=100" --jq '.[].tag_name')

# Data releases are persistent. Check remote metadata before touching local ZIPs.
$pluginTag = 'data-plugins'
$pluginSpec = @((Get-Content -Raw (Join-Path $root 'assets/bundle.json') | ConvertFrom-Json).files | Where-Object { $_.path -like 'donors/*' })
if ($pluginSpec.Count -ne 2) { throw 'Expected two data plugins' }
if ($tags -notcontains $pluginTag) {
    Invoke-GitHubCli release create $pluginTag --repo $repo --target $commit --title 'Polaris Flash Tool — плагины данных' --notes 'Донорские ZIP для анализа и сравнения, не готовые прошивки. Поместите ZIP в plugins рядом с EXE. Программа проверяет SHA-256.' --prerelease --latest=false
}
function Get-PluginRelease {
    ((Invoke-GitHubCli api "repos/$repo/releases/tags/$pluginTag") -join "`n") | ConvertFrom-Json
}
$pluginRelease = Get-PluginRelease
$uploadedPlugins = 0
foreach ($item in $pluginSpec) {
    $name = [IO.Path]::GetFileName($item.path)
    $remote = @($pluginRelease.assets | Where-Object { $_.name -ceq $name })
    $decision = Get-PluginDecision $item $remote
    if ($decision -eq 'reuse') {
        Write-Host "Plugin unchanged; reusing existing release asset: $name"
        continue
    }
    if ($decision -eq 'unknown') {
        throw "Cannot verify published plugin digest: $name. Refusing to overwrite an existing asset."
    }
    # Only new or changed archives require local data and an actual upload.
    $file = Get-Item -LiteralPath (Join-Path $root $item.path)
    if ($file.Length -ne $item.bytes -or (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne $item.sha256) { throw "Invalid plugin: $($item.path)" }
    if ($decision -eq 'create') {
        Invoke-GitHubCli release upload $pluginTag $file.FullName --repo $repo
    } else {
        Invoke-GitHubCli release upload $pluginTag $file.FullName --repo $repo --clobber
    }
    $uploadedPlugins++
}
# Verify both published packages without downloading or replacing identical files.
$pluginRelease = Get-PluginRelease
foreach ($item in $pluginSpec) {
    $name = [IO.Path]::GetFileName($item.path)
    $remote = @($pluginRelease.assets | Where-Object { $_.name -ceq $name })
    if ((Get-PluginDecision $item $remote) -ne 'reuse') { throw "Plugin publication verification failed: $name" }
}
Write-Host "Plugins uploaded: $uploadedPlugins; unchanged: $($pluginSpec.Count - $uploadedPlugins)."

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
)) { throw 'Invalid executable metadata or source commit' }
$hash = (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Host "PolarisFlashTool.exe $version ($($exe.Length) bytes) SHA-256 $hash"
# A pure decision function; no remote writes or local ZIP access for unchanged assets.
function Get-PluginDecision($item, [object[]]$remote) {
    if ($remote.Count -eq 0) { return 'create' }
    if ($remote.Count -ne 1 -or $remote[0].state -ne 'uploaded' -or
        $remote[0].digest -notmatch '^sha256:[0-9a-fA-F]{64}$') { return 'unknown' }
    $expected = "sha256:$($item.sha256)"
    if ($remote[0].digest -ieq $expected) {
        if ($remote[0].size -eq $item.bytes) { return 'reuse' }
        return 'unknown'
    }
    return 'replace'
}
function Test-PluginDecision {
    $sha = 'a' * 64
    $spec = @{bytes=100;sha256=$sha}
    $same = @{state='uploaded';size=100;digest="sha256:$sha"}
    $changed = @{state='uploaded';size=100;digest=('sha256:' + ('b' * 64))}
    $missingDigest = @{state='uploaded';size=100;digest=$null}
    $wrongSize = @{state='uploaded';size=99;digest="sha256:$sha"}
    if ((Get-PluginDecision $spec @()) -ne 'create' -or
        (Get-PluginDecision $spec @($same)) -ne 'reuse' -or
        (Get-PluginDecision $spec @($changed)) -ne 'replace' -or
        (Get-PluginDecision $spec @($missingDigest)) -ne 'unknown' -or
        (Get-PluginDecision $spec @($wrongSize)) -ne 'unknown' -or
        (Get-PluginDecision $spec @($same,$same)) -ne 'unknown') { throw 'Plugin publication policy regression' }
    Write-Host 'Plugin publication policy tests passed.'
}
Test-PluginDecision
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

# Data releases are persistent. Check remote metadata before touching local ZIPs.
$pluginTag = 'data-plugins'
$pluginSpec = @((Get-Content -Raw (Join-Path $root 'assets/bundle.json') | ConvertFrom-Json).files | Where-Object { $_.path -like 'donors/*' })
if ($pluginSpec.Count -ne 2) { throw 'Expected two data plugins' }
if ($tags -notcontains $pluginTag) {
    Invoke-GitHubCli release create $pluginTag --repo $repo --target $commit --title 'Polaris Flash Tool — плагины данных' --notes 'Донорские ZIP для анализа и сравнения, не готовые прошивки. Поместите ZIP в plugins рядом с EXE. Программа проверяет SHA-256.' --prerelease --latest=false
}
function Get-PluginRelease {
    ((Invoke-GitHubCli api "repos/$repo/releases/tags/$pluginTag") -join "`n") | ConvertFrom-Json
}
$pluginRelease = Get-PluginRelease
$uploadedPlugins = 0
foreach ($item in $pluginSpec) {
    $name = [IO.Path]::GetFileName($item.path)
    $remote = @($pluginRelease.assets | Where-Object { $_.name -ceq $name })
    $decision = Get-PluginDecision $item $remote
    if ($decision -eq 'reuse') {
        Write-Host "Plugin unchanged; reusing existing release asset: $name"
        continue
    }
    if ($decision -eq 'unknown') {
        throw "Cannot verify published plugin digest: $name. Refusing to overwrite an existing asset."
    }
    # Only new or changed archives require local data and an actual upload.
    $file = Get-Item -LiteralPath (Join-Path $root $item.path)
    if ($file.Length -ne $item.bytes -or (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne $item.sha256) { throw "Invalid plugin: $($item.path)" }
    if ($decision -eq 'create') {
        Invoke-GitHubCli release upload $pluginTag $file.FullName --repo $repo
    } else {
        Invoke-GitHubCli release upload $pluginTag $file.FullName --repo $repo --clobber
    }
    $uploadedPlugins++
}
# Verify both published packages without downloading or replacing identical files.
$pluginRelease = Get-PluginRelease
foreach ($item in $pluginSpec) {
    $name = [IO.Path]::GetFileName($item.path)
    $remote = @($pluginRelease.assets | Where-Object { $_.name -ceq $name })
    if ((Get-PluginDecision $item $remote) -ne 'reuse') { throw "Plugin publication verification failed: $name" }
}
Write-Host "Plugins uploaded: $uploadedPlugins; unchanged: $($pluginSpec.Count - $uploadedPlugins)."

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
# Verify the actual public release JSON with the same production parser
# used by the desktop updater. Digest metadata can take a moment to settle.
$metadata = Join-Path $env:RUNNER_TEMP 'polaris-preview-release.json'
$report = Join-Path $env:RUNNER_TEMP 'polaris-preview-update-error.txt'
$verified = $false
for ($attempt=0; $attempt -lt 3; $attempt++) {
    $json = (Invoke-GitHubCli api "repos/$repo/releases/tags/$tag") -join "`n"
    $final = $json | ConvertFrom-Json
    if (@($final.assets).Count -eq 1 -and $final.assets[0].name -ceq $exe.Name -and
        $final.assets[0].size -eq $exe.Length -and $final.assets[0].state -eq 'uploaded' -and
        $final.assets[0].digest -ieq "sha256:$hash") {
        $json | Set-Content -LiteralPath $metadata -Encoding utf8
        if (Test-Path -LiteralPath $report) { Remove-Item -LiteralPath $report }
        $test = Start-Process -FilePath $exe.FullName -ArgumentList @('--verify-app-release', ('"' + $metadata + '"'), ('"' + $report + '"')) -Wait -PassThru
        if ($test.ExitCode -ne 0) {
            if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report }
            throw 'Desktop updater rejected published release metadata'
        }
        $verified = $true
        break
    }
    Start-Sleep -Seconds 3
}
if (!$verified) { throw 'Published executable digest or size not confirmed' }
Write-Host 'Published release accepted by desktop updater.'
Write-Host $final.html_url
