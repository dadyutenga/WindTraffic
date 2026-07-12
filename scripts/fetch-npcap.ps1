# Download the official Npcap free installer into third_party/npcap/
# for local packaging. See third_party/npcap/README.md for license notes.
param(
    [string]$Version = "1.88",
    [string]$OutDir = ""
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrEmpty($OutDir)) {
    $OutDir = Join-Path $Root "third_party\npcap"
}

New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
$url = "https://npcap.com/dist/npcap-$Version.exe"
$dest = Join-Path $OutDir "npcap-installer.exe"
$versioned = Join-Path $OutDir "npcap-$Version.exe"

Write-Host "==> Downloading Npcap $Version free installer" -ForegroundColor Cyan
Write-Host "    $url"
Write-Host ""
Write-Host "LICENSE: Free Npcap may NOT be externally redistributed." -ForegroundColor Yellow
Write-Host "         Public/commercial shipping requires Npcap OEM Redistribution." -ForegroundColor Yellow
Write-Host "         https://npcap.com/oem/redist.html" -ForegroundColor Yellow
Write-Host ""

Invoke-WebRequest -Uri $url -OutFile $dest -UseBasicParsing
Copy-Item $dest $versioned -Force

$hash = (Get-FileHash -Algorithm SHA256 $dest).Hash
Write-Host "==> Saved: $dest" -ForegroundColor Green
Write-Host "    SHA-256: $hash"
Write-Host "    Size: $((Get-Item $dest).Length) bytes"
