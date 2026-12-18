#!/usr/bin/env pwsh
Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = $PSScriptRoot
$outDir = Join-Path $repoRoot "publish"

Write-Host "Cleaning old release files..."
$pathsToClean = @(
    $outDir,
    (Join-Path $repoRoot "src\DayAhead.App\bin\Release"),
    (Join-Path $repoRoot "src\DayAhead.Core\bin\Release"),
    (Join-Path $repoRoot "tests\DayAhead.Tests\bin\Release")
)
foreach ($p in $pathsToClean) {
    if (Test-Path $p) {
        Remove-Item -Recurse -Force $p
    }
}

Write-Host "Publishing self-contained single-file DayAhead.exe..."
dotnet publish (Join-Path $repoRoot "src\DayAhead.App\DayAhead.App.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $outDir

if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$exe = Get-Item (Join-Path $outDir "DayAhead.exe")
$sizeMb = [Math]::Round($exe.Length / 1MB, 2)
Write-Host ""
Write-Host "Published: $($exe.FullName) ($sizeMb MB)"
