# push-inbox.ps1 — положить файл в ветку agents без git
#
#   powershell -ExecutionPolicy Bypass -File tools\push-inbox.ps1 -Path "C:\путь\ideas.html"
#
# Токен берётся из переменной окружения TOKEN (права на запись в репозиторий).
# Файл кладётся в INBOX\ под своим именем; повторный запуск обновляет его.

param(
    [Parameter(Mandatory = $true)][string]$Path,
    [string]$Name = "",
    [string]$Branch = "agents",
    [string]$Owner = "NineUPFLOW",
    [string]$Repo = "Zephyron"
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path -LiteralPath $Path)) { throw "нет файла: $Path" }
if (-not $env:TOKEN) { throw "не задан TOKEN" }

if (-not $Name) { $Name = Split-Path -Leaf $Path }
$target = "INBOX/$Name"
$api = "https://api.github.com/repos/$Owner/$Repo/contents/$target"
$headers = @{
    Authorization          = "Bearer $env:TOKEN"
    Accept                 = "application/vnd.github+json"
    "X-GitHub-Api-Version" = "2022-11-28"
}

$sha = $null
try {
    $existing = Invoke-RestMethod -Uri "$api`?ref=$Branch" -Headers $headers -Method Get
    $sha = $existing.sha
} catch {
    $sha = $null
}

$body = @{
    message = "inbox: $Name"
    content = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Path)))
    branch  = $Branch
}
if ($sha) { $body.sha = $sha }

$result = Invoke-RestMethod -Uri $api -Headers $headers -Method Put -Body ($body | ConvertTo-Json -Depth 4) -ContentType "application/json"
Write-Host "готово: $target, коммит $($result.commit.sha.Substring(0,7))"
