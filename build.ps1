# Build all converter .csproj files (no .sln).
# Usage: .\build.ps1 [-Configuration Debug|Release]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

$projects = @(
    'L2.Core\L2.Core.csproj',
    'L2.UnrealPackageReader\L2.UnrealPackageReader.csproj',
    'L2.Convert.Texture\L2.Convert.Texture.csproj',
    'L2.Convert.Mesh\L2.Convert.Mesh.csproj',
    'L2.Convert.MaterialMeta\L2.Convert.MaterialMeta.csproj',
    'L2.Convert.Animation\L2.Convert.Animation.csproj',
    'L2.Convert.Audio\L2.Convert.Audio.csproj',
    'L2.Convert.Dat\L2.Convert.Dat.csproj',
    'L2.Convert.Env\L2.Convert.Env.csproj',
    'L2.Convert.Map\L2.Convert.Map.csproj',
    'L2.Convert.Cli\L2.Convert.Cli.csproj',
    'PackageReaderTest\PackageReaderTest.csproj'
)

$failed = @()
foreach ($rel in $projects) {
    $path = Join-Path $root $rel
    if (-not (Test-Path $path)) {
        Write-Host "SKIP missing: $rel"
        continue
    }
    Write-Host "=== $rel ==="
    dotnet build $path -c $Configuration -v minimal
    if ($LASTEXITCODE -ne 0) {
        $failed += $rel
    }
}

if ($failed.Count -gt 0) {
    Write-Host "BUILD FAILED ($($failed.Count)):"
    $failed | ForEach-Object { Write-Host "  $_" }
    exit 1
}

Write-Host "BUILD OK - $($projects.Count) projects, Configuration=$Configuration"
exit 0
