param([switch]$ValidateOnly)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$commit = git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-f]{40}$') { throw 'Cannot resolve build commit' }

$exe = Get-Item -LiteralPath (Join-Path $root 'publish/PolarisFlashTool.exe')
$version = $exe.VersionInfo.ProductVersion
if (!$version -or $exe.Length -le 0 -or $version -notmatch ('^[0-9]+\.[0-9]+\.[0-9]+\+'+$commit+'$')) { throw 'Invalid executable metadata or source commit' }
$hash = (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Host "PolarisFlashTool.exe $version ($($exe.Length) bytes) SHA-256 $hash"
if ($ValidateOnly) { return }

function Invoke-GitHubCli {
    $result = & gh @args
    if ($LASTEXITCODE -ne 0) { throw "GitHub CLI failed ($LASTEXITCODE)" }
    $result
}
$repo = $env:GITHUB_REPOSITORY
function MainIsCurrent { (Invoke-GitHubCli api "repos/$repo/git/ref/heads/main" --jq '.object.sha') -ceq $commit }
if (!(MainIsCurrent)) {
    Write-Host 'Main advanced; skipping outdated release publication.'
    return
}

& (Join-Path $PSScriptRoot 'publish-data.ps1') -Repository $repo
if (!(MainIsCurrent)) {
    Write-Host 'Main advanced during data publication; leaving the current EXE in place.'
    return
}

$tag = 'windows-full-preview'
$title = 'Polaris Flash Tool — Windows x64 (один EXE)'
$notes = @"
Версия: $version

Скачайте и запустите PolarisFlashTool.exe на Windows 10/11 x64. Драйверы, временные загрузчики и среда .NET входят в комплект. Выберите модель и нажмите «Начать проверку».

В боковом меню доступны проверка, резервные копии, восстановление и справка. Простое восстановление PVCR 5001 и 5004 запускается с главной. Перед записью программа показывает план и результаты проверок.

Мастер скачивает нужный донорский ZIP или сервисный IMG и сверяет SHA-256. Для PVCR 5004 аварийный сценарий открывается через «Восстановление → Показать операции». Исходная копия этой платы выбирается локально. [Руководство](https://github.com/$repo/blob/$commit/docs/usage.md)

SHA-256: $hash

Коммит: $commit
"@
$notesFile = Join-Path $env:RUNNER_TEMP 'polaris-preview-notes.md'
Set-Content -LiteralPath $notesFile -Encoding UTF8 -Value $notes
$tags = @(Invoke-GitHubCli api --paginate "repos/$repo/releases?per_page=100" --jq '.[].tag_name')
if ($tags -contains $tag) {
    Invoke-GitHubCli release upload $tag $exe.FullName --repo $repo --clobber
    Invoke-GitHubCli release edit $tag --repo $repo --title $title --notes-file $notesFile --prerelease=false --latest
} else {
    Invoke-GitHubCli release create $tag $exe.FullName --repo $repo --target $commit --title $title --notes-file $notesFile --latest
}

# Verify the actual public release JSON with the production updater parser.
$metadata = Join-Path $env:RUNNER_TEMP 'polaris-preview-release.json'
$report = Join-Path $env:RUNNER_TEMP 'polaris-preview-update-error.txt'
$verified = $false
for ($attempt=0; $attempt -lt 3; $attempt++) {
    $json = (Invoke-GitHubCli api "repos/$repo/releases/latest") -join "`n"
    $final = $json | ConvertFrom-Json
    if ($final.tag_name -ceq $tag -and !$final.prerelease -and @($final.assets).Count -eq 1 -and
        $final.assets[0].name -ceq $exe.Name -and $final.assets[0].size -eq $exe.Length -and
        $final.assets[0].state -eq 'uploaded' -and $final.assets[0].digest -ieq "sha256:$hash") {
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
if (!$verified) { throw 'Latest release did not contain the tested executable and SHA-256' }
Write-Host 'Latest release accepted by desktop updater.'
Write-Host $final.html_url
