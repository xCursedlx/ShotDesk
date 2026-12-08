# Выкладывает новую версию, чтобы у всех ShotDesk сам предложил обновиться.
#   Яндекс Диск: -YandexFolder "D:\Yandex.Disk\ShotDesk"  (папка, которую клиент Яндекс Диска синхронизирует и которая открыта по ссылке)
#   GitHub:      -GitHubRepo "owner/repo"                 (нужен установленный и авторизованный gh)
# Можно оба сразу. Пример:
#   powershell -ExecutionPolicy Bypass -File scripts\publish-release.ps1 -Version 1.3.1 -Notes "Что нового" -YandexFolder "D:\Yandex.Disk\ShotDesk"
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Notes = "",
    [string]$YandexFolder = "",
    [string]$GitHubRepo = "",
    [string]$SigningKey = "",
    [string]$CloudClientId = ""
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

if (-not $YandexFolder -and -not $GitHubRepo) { throw "Укажите -YandexFolder и/или -GitHubRepo" }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Версия должна быть из трёх чисел (например, 1.7.1): программа читает только три" }

# 1. Тесты: релиз с упавшим тестом не выкладывается
$testProj = Get-ChildItem -Path (Join-Path $root "tests") -Recurse -Filter *.csproj | Select-Object -First 1
if ($testProj) {
    dotnet test $testProj.FullName -c Release
    if ($LASTEXITCODE -ne 0) { throw "Тесты не прошли, релиз остановлен" }
}

# 2. Версия в проекте приводится к выпускаемой (иначе сборка через dotnet run считает себя старой и предлагает обновиться)
$csproj = Join-Path $root "src\ShotDesk.App\ShotDesk.App.csproj"
$xml = [IO.File]::ReadAllText($csproj)
$new = [regex]::Replace($xml, '<Version>[^<]*</Version>', "<Version>$Version</Version>")
if ($new -ne $xml) { [IO.File]::WriteAllText($csproj, $new, (New-Object Text.UTF8Encoding($false))); Write-Host "Версия в ShotDesk.App.csproj: $Version" }

# 3. Состояние git: незакоммиченное не мешает выпуску, но об этом стоит знать
$git = Get-Command git -ErrorAction SilentlyContinue
$gitDirty = $false
if ($git -and (Test-Path (Join-Path $root ".git"))) {
    $gitDirty = [bool](git -C $root status --porcelain)
    if ($gitDirty) { Write-Warning "В репозитории есть незакоммиченные изменения: тег будет поставлен после коммита (подсказка в конце)." }
}

& (Join-Path $PSScriptRoot "build-installer.ps1") -Version $Version -Notes $Notes -SigningKey $SigningKey -CloudClientId $CloudClientId
if ($LASTEXITCODE -ne 0) { throw "Сборка установщика не удалась" }

$setup = Join-Path $root "installer\Output\ShotDesk_Setup_$Version.exe"
$manifest = Join-Path $root "installer\Output\version.json"

if ($YandexFolder) {
    if (-not (Test-Path $YandexFolder)) { throw "Папка не найдена: $YandexFolder" }
    # сначала установщик, потом version.json: пока файл не доехал, новая версия не объявляется
    Copy-Item $setup $YandexFolder -Force
    Copy-Item $manifest $YandexFolder -Force
    Write-Host "Скопировано в $YandexFolder. Дождитесь, пока клиент Яндекс Диска закончит синхронизацию."
}

if ($GitHubRepo) {
    $gh = Get-Command gh -ErrorAction SilentlyContinue
    if (-not $gh) { throw "gh не найден. Установка: winget install --id GitHub.cli -e, затем gh auth login" }
    $body = if ($Notes) { $Notes } else { "ShotDesk $Version" }
    gh release create "v$Version" $setup $manifest --repo $GitHubRepo --title "ShotDesk $Version" --notes $body
    if ($LASTEXITCODE -ne 0) { throw "Не удалось создать релиз на GitHub" }
}
Write-Host "Версия $Version выложена."

# 4. Тег v$Version на текущем коммите, если всё закоммичено; иначе подсказка
if ($git -and (Test-Path (Join-Path $root ".git"))) {
    if ($gitDirty -or (git -C $root status --porcelain)) {
        Write-Host "Дальше: git add .; git commit -m `"ShotDesk $Version`"; git tag v$Version; git push; git push origin v$Version"
    } elseif (-not (git -C $root tag --list "v$Version")) {
        git -C $root tag "v$Version"
        Write-Host "Поставлен тег v$Version. Отправить: git push origin v$Version"
    }
}
