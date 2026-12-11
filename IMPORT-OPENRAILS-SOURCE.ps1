param(
    [Parameter(Mandatory = $true)]
    [string]$ZipPath
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$ZipPath = (Resolve-Path -LiteralPath $ZipPath).Path

Write-Host "Repository: $repoRoot"
Write-Host "Archive:    $ZipPath"

$insideRepo = git -C $repoRoot rev-parse --is-inside-work-tree 2>$null
if ($LASTEXITCODE -ne 0 -or $insideRepo -ne "true") {
    throw "Ця папка не є Git-сховищем."
}

$branch = (git -C $repoRoot branch --show-current).Trim()
if ($branch -ne "main") {
    throw "Зараз активна гілка '$branch'. Перейдіть на main і запустіть скрипт знову."
}

$sourceDir = Join-Path $repoRoot "Source"
if (Test-Path -LiteralPath $sourceDir) {
    throw "Папка Source вже існує. Скрипт зупинено, щоб не перезаписати наявні файли."
}

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
try {
    $entries = $archive.Entries
    if ($entries.Count -ne 2019) {
        throw "Неочікувана кількість записів в архіві: $($entries.Count). Очікувалося 2019."
    }

    $totalBytes = [int64]0
    foreach ($entry in $entries) {
        $name = $entry.FullName.Replace('\', '/')
        if (-not $name.StartsWith("Source/")) {
            throw "Архів містить шлях поза Source/: $name"
        }
        if ($name.StartsWith("/") -or $name.Split("/") -contains "..") {
            throw "Небезпечний шлях в архіві: $name"
        }
        if ($entry.Length -ge 100MB) {
            throw "Файл перевищує ліміт GitHub 100 MB: $name"
        }
        $totalBytes += $entry.Length
    }
    if ($totalBytes -gt 1GB) {
        throw "Розмір розпакованих даних перевищує захисний ліміт 1 GB."
    }
    Write-Host ("Записів: {0}; розмір після розпакування: {1:N1} MB" -f $entries.Count, ($totalBytes / 1MB))
}
finally {
    $archive.Dispose()
}

Expand-Archive -LiteralPath $ZipPath -DestinationPath $repoRoot

if (-not (Test-Path -LiteralPath $sourceDir)) {
    throw "Після розпакування папку Source не знайдено."
}

$fileCount = (Get-ChildItem -LiteralPath $sourceDir -Recurse -File).Count
Write-Host "Розпаковано файлів: $fileCount"

git -C $repoRoot add -- Source
if ($LASTEXITCODE -ne 0) { throw "git add завершився з помилкою." }

git -C $repoRoot diff --cached --check
if ($LASTEXITCODE -ne 0) {
    Write-Warning "Знайдено стилістичні whitespace-попередження в оригінальному вихідному коді; імпорт не скасовується."
}

git -C $repoRoot commit -m "Import Open Rails 1.6.1 source"
if ($LASTEXITCODE -ne 0) { throw "git commit завершився з помилкою." }

git -C $repoRoot push origin main
if ($LASTEXITCODE -ne 0) { throw "git push завершився з помилкою. Локальний коміт залишився у сховищі." }

Write-Host "Готово: вихідний код Open Rails 1.6.1 додано до гілки main."
