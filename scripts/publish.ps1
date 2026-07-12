# Publish WindTraffic as a self-contained single-file win-x64 build.
# Optionally compile the Inno Setup installer if ISCC is on PATH.
param(
    [string]$Configuration = "Release",
    [string]$Version = "1.0.0",
    [switch]$Installer
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$Project = Join-Path $Root "WindTraffic\WindTraffic.csproj"
$OutDir = Join-Path $Root "publish\win-x64"
$DistDir = Join-Path $Root "dist"

Write-Host "==> Publishing WindTraffic $Version (self-contained, single-file, win-x64)" -ForegroundColor Cyan

if (Test-Path $OutDir) {
    Remove-Item -Recurse -Force $OutDir
}
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
New-Item -ItemType Directory -Path $DistDir -Force | Out-Null

dotnet publish $Project `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:Version=$Version `
    -p:AssemblyVersion=$Version.0 `
    -p:FileVersion=$Version.0 `
    -p:InformationalVersion=$Version `
    -o $OutDir

if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

$exe = Join-Path $OutDir "WindTraffic.exe"
if (-not (Test-Path $exe)) { throw "Published exe not found: $exe" }

Write-Host "==> Published: $exe" -ForegroundColor Green

# SHA-256 of the published exe (useful for interim testing; installer hash is preferred for releases)
$hash = (Get-FileHash -Algorithm SHA256 $exe).Hash
Write-Host "    SHA-256 (exe): $hash"

if ($Installer) {
    $iscc = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles}\Inno Setup 6\ISCC.exe"
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1

    if (-not $iscc) {
        Write-Warning "Inno Setup 6 (ISCC.exe) not found. Install from https://jrsoftware.org/isinfo.php"
        Write-Warning "Skipping installer build. Publish output is ready at $OutDir"
        exit 0
    }

    $iss = Join-Path $Root "installer\WindTraffic.iss"
    Write-Host "==> Building installer with $iscc" -ForegroundColor Cyan
    & $iscc $iss
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup compile failed" }

    $setup = Join-Path $DistDir "WindTraffic-Setup-v$Version.exe"
    if (Test-Path $setup) {
        $setupHash = (Get-FileHash -Algorithm SHA256 $setup).Hash
        Write-Host "==> Installer: $setup" -ForegroundColor Green
        Write-Host "    SHA-256 (installer): $setupHash"
        $setupHash | Set-Content -Path (Join-Path $DistDir "WindTraffic-Setup-v$Version.sha256.txt")
    }
}

Write-Host "Done." -ForegroundColor Green
