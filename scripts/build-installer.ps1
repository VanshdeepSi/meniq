param(
    [string]$Configuration = "Release",
    [string]$DotnetExe = ""
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $RepoRoot
try {
    $Version = (Get-Content -Path (Join-Path $RepoRoot "version.txt") -Raw).Trim()
    if ([string]::IsNullOrWhiteSpace($Version)) { $Version = "1.2.0" }

    if ([string]::IsNullOrWhiteSpace($DotnetExe)) {
        if (Test-Path "D:\tools\dotnet\dotnet.exe") { $DotnetExe = "D:\tools\dotnet\dotnet.exe" }
        else { $DotnetExe = "dotnet" }
    }

    $PublishDir = Join-Path $RepoRoot "publish\win-x64"
    $DistDir = Join-Path $RepoRoot "dist"
    New-Item -ItemType Directory -Force -Path $PublishDir | Out-Null
    New-Item -ItemType Directory -Force -Path $DistDir | Out-Null

    Write-Host "Publishing meniq $Version (win-x64 single-file ReadyToRun)..." -ForegroundColor Cyan
    & $DotnetExe publish (Join-Path $RepoRoot "OpenPixel.csproj") `
        -c $Configuration `
        -r win-x64 `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:PublishReadyToRun=true `
        -p:SkipRootRefresh=true `
        -o $PublishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

    $PublishedExe = Join-Path $PublishDir "meniq.exe"
    if (!(Test-Path $PublishedExe)) { throw "Published binary missing: $PublishedExe" }

    $PortableExe = Join-Path $DistDir "meniq-Portable-x64.exe"
    Copy-Item -Path $PublishedExe -Destination $PortableExe -Force
    Write-Host "Created portable binary: $PortableExe" -ForegroundColor Green

    $IsccCandidates = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "C:\ProgramData\chocolatey\bin\ISCC.exe"
    )
    $IsccExe = $IsccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $IsccExe) {
        $cmd = Get-Command iscc -ErrorAction SilentlyContinue
        if ($cmd) { $IsccExe = $cmd.Source }
    }

    $SetupExe = Join-Path $DistDir "meniq-Setup-x64.exe"
    if ($IsccExe) {
        Write-Host "Compiling Inno Setup installer with $IsccExe..." -ForegroundColor Cyan
        & $IsccExe "/DAppVersion=$Version" (Join-Path $RepoRoot "installer\meniq.iss")
        if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }
        Write-Host "Created Windows setup installer: $SetupExe" -ForegroundColor Green
    } else {
        Write-Warning "Inno Setup 6 (ISCC.exe) not found locally; skipped meniq-Setup-x64.exe compilation. GitHub Actions release workflow will build it."
    }

    $HashLines = @()
    foreach ($file in @("meniq-Setup-x64.exe", "meniq-Portable-x64.exe")) {
        $full = Join-Path $DistDir $file
        if (Test-Path $full) {
            $hash = (Get-FileHash -Path $full -Algorithm SHA256).Hash.ToLowerInvariant()
            $HashLines += "$hash  $file"
        }
    }
    $HashLines | Set-Content -Path (Join-Path $DistDir "SHA256SUMS.txt") -Encoding ascii
    Write-Host "Wrote SHA256SUMS.txt:" -ForegroundColor Cyan
    $HashLines | ForEach-Object { Write-Host "  $_" }
}
finally {
    Pop-Location
}
