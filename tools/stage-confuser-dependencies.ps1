param(
    [string]$Configuration = "Release",
    [string]$ConfuserRoot = "",
    [string]$KoiRoot = "..\KoiVM",
    [string]$DotNet = "dotnet"
)

if ([string]::IsNullOrEmpty($ConfuserRoot)) { $ConfuserRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path }
if (-not [System.IO.Path]::IsPathRooted($KoiRoot)) { $KoiRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot $KoiRoot)) }

$ErrorActionPreference = "Stop"

Write-Host "=== Stage ConfuserEx dependencies for KoiVM ==="
Write-Host "Source: $ConfuserRoot"
Write-Host "Target: $KoiRoot\$Configuration\bin\"

# Build ConfuserEx from parent project
Write-Host ""
Write-Host "[1] Building ConfuserEx..."
Push-Location $ConfuserRoot
try {
    & $DotNet build ".\Confuser.CLI\Confuser.CLI.csproj" -c $Configuration -p:UseSharedCompilation=false -v:minimal --nologo
    if ($LASTEXITCODE -ne 0) { throw "ConfuserEx build failed" }
}
finally { Pop-Location }

# Copy assemblies to KoiVM dependency location
$targetDir = "$KoiRoot\$Configuration\bin"
if (-not (Test-Path $targetDir)) {
    New-Item -ItemType Directory -Path $targetDir -Force | Out-Null
}

$assemblies = @(
    "Confuser.Core.dll",
    "Confuser.DynCipher.dll",
    "Confuser.Protections.dll",
    "Confuser.Renamer.dll",
    "Confuser.Runtime.dll",
    "dnlib.dll"
)

Write-Host ""
Write-Host "[2] Copying assemblies..."
foreach ($asm in $assemblies) {
    $src = "$ConfuserRoot\$Configuration\bin\$asm"
    if (Test-Path $src) {
        Copy-Item $src $targetDir -Force
        Write-Host "  $asm -> $targetDir"
    }
    else {
        Write-Warning "  NOT FOUND: $src"
    }
}

Write-Host ""
Write-Host "=== Staging complete ==="
Write-Host "KoiVM can now be built with: tools\build-koi.ps1 -Configuration $Configuration"
