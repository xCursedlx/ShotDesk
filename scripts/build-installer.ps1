# Сборка установщика ShotDesk. Запуск из корня проекта:
#   powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1 -Version 1.3.1 -Notes "Что нового"
# Адрес обновлений зашивается в установщик, чтобы у друга ничего не нужно было вводить: его берут из -UpdateSource
# или из файла scripts\update-source.txt (по источнику в строке: репозиторий GitHub owner/repo и/или ссылка на публичную папку Яндекс Диска).
# Источников может быть несколько: программа берёт самую новую версию из всех.
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Notes = "",
    [string]$UpdateSource = "",
    # Файл закрытого ключа подписи (создаётся командой sign-keygen). Можно задать и переменной SHOTDESK_SIGNING_KEY.
    [string]$SigningKey = "",
    # client_id приложения Яндекса для облака: зашивается в установщик (файл cloud-client.txt рядом с программой). Можно задать и файлом scripts\cloud-client.txt.
    [string]$CloudClientId = ""
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

if (-not $UpdateSource) {
    $cfg = Join-Path $PSScriptRoot "update-source.txt"
    if (Test-Path $cfg) {
        $UpdateSource = (Get-Content $cfg -Encoding UTF8 | Where-Object { $_.Trim() -and -not $_.Trim().StartsWith("#") }) -join ";"
    }
}

if (-not $CloudClientId) {
    $cc = Join-Path $PSScriptRoot "cloud-client.txt"
    if (Test-Path $cc) { $CloudClientId = (Get-Content $cc -Encoding UTF8 | Where-Object { $_.Trim() -and -not $_.Trim().StartsWith("#") } | Select-Object -First 1) }
}

$out = Join-Path $root "installer\publish"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

# Самодостаточная сборка: друг может не ставить .NET
dotnet publish src\ShotDesk.App -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=false -p:SatelliteResourceLanguages=ru -p:Version=$Version -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish завершился с ошибкой" }

if ($UpdateSource) {
    [IO.File]::WriteAllText((Join-Path $out "update-source.txt"), $UpdateSource.Trim() + "`r`n", (New-Object Text.UTF8Encoding($false)))
    Write-Host "Источник обновлений зашит в установщик: $UpdateSource"
} else {
    Write-Warning "Источник обновлений не задан: программа не будет искать новые версии. Укажите -UpdateSource или scripts\update-source.txt"
}

if ($CloudClientId -and $CloudClientId.Trim()) {
    [IO.File]::WriteAllText((Join-Path $out "cloud-client.txt"), $CloudClientId.Trim() + "`r`n", (New-Object Text.UTF8Encoding($false)))
    Write-Host "client_id облака зашит в установщик."
} else {
    Write-Warning "client_id облака не задан: у друзей облако не заработает. Укажите -CloudClientId или scripts\cloud-client.txt"
}

# Google Drive (1.8.1): client_id и секрет приложения из scripts\cloud-google.txt (две строки: client_id, затем client secret).
# Для приложений на компьютере Google секрет не считается секретным, но файл всё равно не попадает в git.
$gc = Join-Path $PSScriptRoot "cloud-google.txt"
if (Test-Path $gc) {
    $gl = @(Get-Content $gc -Encoding UTF8 | ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith("#") } | Select-Object -First 2)
    if ($gl.Count -ge 1 -and $gl[0] -notmatch '[<>]') {
        [IO.File]::WriteAllText((Join-Path $out "cloud-google.txt"), ($gl -join "`r`n") + "`r`n", (New-Object Text.UTF8Encoding($false)))
        Write-Host "Данные приложения Google зашиты в установщик."
    } else { Write-Warning "scripts\cloud-google.txt заполнен неверно (нужны client_id и секрет в двух строках): Google в установщик не попал." }
} else {
    Write-Warning "scripts\cloud-google.txt не найден: у друзей Google Drive не заработает, пока они не введут client_id и секрет вручную."
}

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 не найден. Установка: winget install --id JRSoftware.InnoSetup -e" }

& $iscc "/DAppVersion=$Version" "installer\ShotDesk.iss"
if ($LASTEXITCODE -ne 0) { throw "Inno Setup завершился с ошибкой" }

# version.json: описание изменений и контрольная сумма (программа проверяет её перед установкой)
$setup = Join-Path $root "installer\Output\ShotDesk_Setup_$Version.exe"
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash
$entry = [ordered]@{ version = $Version; notes = $Notes; sha256 = $hash }
if (-not $SigningKey) { $SigningKey = $env:SHOTDESK_SIGNING_KEY }
if ($SigningKey) {
    if (-not (Test-Path $SigningKey)) { throw "Файл ключа подписи не найден: $SigningKey" }
    $parts = (& dotnet run --project src\ShotDesk.Cli -c Release -- sign --key $SigningKey --file $setup --version $Version | Select-Object -Last 1).Trim().Split(" ")
    if ($LASTEXITCODE -ne 0 -or $parts.Count -ne 2 -or $parts[0] -ne $hash) { throw "Не удалось подписать установщик" }
    $entry.signature = $parts[1]
    Write-Host "Установщик подписан."
} else {
    Write-Warning "Ключ подписи не задан: version.json без подписи. Программы, в которые зашит открытый ключ, такое обновление не примут."
}
$manifest = $entry | ConvertTo-Json
[IO.File]::WriteAllText((Join-Path $root "installer\Output\version.json"), $manifest, (New-Object Text.UTF8Encoding($false)))

Write-Host "Готово: installer\Output\ShotDesk_Setup_$Version.exe"
Write-Host "        installer\Output\version.json"
