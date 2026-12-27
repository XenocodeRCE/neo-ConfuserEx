#requires -Version 7.0
[CmdletBinding()]
param(
    [string[]]$Profiles = @(),
    [string[]]$Strategies = @('default', 'dont_rename', 'keep_names', 'only_cflow', 'no_cflow'),
    [int]$Passes = 1,
    [int]$TestIterations = 1,
    [int]$ProcessTimeoutSec = 180,
    [int]$ThrottleLimit = 1,
    [string]$OutDir = '',
    [string]$ObfuscationCacheDir = '',
    [string]$DnSpyConsoleDll = '',
    [string]$DotNet = 'dotnet',
    [switch]$BuildConfuser,
    [switch]$BuildDe4dot,
    [switch]$SkipDecompile
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$releaseDir = Join-Path $repo 'UnitTest\bin\Release'
$pipeline = Join-Path $PSScriptRoot 'de4dot-pipeline.ps1'
if ([string]::IsNullOrWhiteSpace($OutDir)) { $OutDir = Join-Path $releaseDir 'de4dot-matrix' }
if ([string]::IsNullOrWhiteSpace($ObfuscationCacheDir)) { $ObfuscationCacheDir = Join-Path $OutDir '_obf-cache' }
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null

$strategyArgs = [ordered]@{
    default     = @()
    dont_rename = @('--dont-rename')
    keep_names  = @('--keep-names', 'ntpefmagd')
    only_cflow  = @('--only-cflow-deob')
    no_cflow    = @('--no-cflow-deob')
}
$requestedProfiles = @($Profiles | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$requestedStrategies = @($Strategies | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })

$allSummaryRows = [System.Collections.Generic.List[object]]::new()
$allProfiles = [System.Collections.Generic.List[object]]::new()
$usedStrategies = [System.Collections.Generic.List[string]]::new()

foreach ($strategy in $requestedStrategies) {
    if (-not $strategyArgs.Contains($strategy)) {
        Write-Warning "Stratégie de4dot inconnue: $strategy"
        continue
    }
    Write-Host ("`n### de4dot strategy: {0} [{1}] ###" -f $strategy, (($strategyArgs[$strategy] -join ' ') -replace '^$', 'default')) -ForegroundColor Magenta
    $strategyDir = Join-Path $OutDir $strategy
    $pipelineParams = @{
        Passes = $Passes
        TestIterations = $TestIterations
        ProcessTimeoutSec = $ProcessTimeoutSec
        OutDir = $strategyDir
        DotNet = $DotNet
        StrategyName = $strategy
        De4dotArgs = $strategyArgs[$strategy]
        ThrottleLimit = $ThrottleLimit
        ObfuscationCacheDir = $ObfuscationCacheDir
    }
    if ($requestedProfiles.Count -gt 0) { $pipelineParams.Profiles = $requestedProfiles }
    if (-not [string]::IsNullOrWhiteSpace($DnSpyConsoleDll)) { $pipelineParams.DnSpyConsoleDll = $DnSpyConsoleDll }
    if ($BuildConfuser) { $pipelineParams.BuildConfuser = $true }
    if ($BuildDe4dot) { $pipelineParams.BuildDe4dot = $true }
    if ($SkipDecompile) { $pipelineParams.SkipDecompile = $true }

    & $pipeline @pipelineParams
    $usedStrategies.Add($strategy)

    $summaryPath = Join-Path $strategyDir 'summary.json'
    if (Test-Path $summaryPath) {
        $summary = Get-Content $summaryPath -Raw | ConvertFrom-Json
        foreach ($profile in $summary.Profiles) {
            $allProfiles.Add($profile)
        }
    }
    $csvPath = Join-Path $strategyDir 'summary.csv'
    if (Test-Path $csvPath) {
        foreach ($row in (Import-Csv $csvPath)) {
            $row | Add-Member -NotePropertyName Strategy -NotePropertyValue $strategy -Force
            $allSummaryRows.Add($row)
        }
    }
}

$matrix = [pscustomobject]@{
    GeneratedAt = (Get-Date).ToString('o')
    Strategies = $usedStrategies.ToArray()
    Profiles = $allProfiles.ToArray()
}
Set-Content -Path (Join-Path $OutDir 'matrix-summary.json') -Value ($matrix | ConvertTo-Json -Depth 14) -Encoding UTF8
if ($allSummaryRows.Count -gt 0) {
    $allSummaryRows | Export-Csv -Path (Join-Path $OutDir 'matrix-summary.csv') -NoTypeInformation -Encoding UTF8
}

Write-Host "`n=== MATRIX SUMMARY ===" -ForegroundColor Green
Write-Host ("{0,-22} {1,-12} {2,-20} {3,-16} {4,-5} {5,-8} {6,12} {7,12}" -f 'Profile', 'Strategy', 'P1out', 'Detect', 'P1err', 'DecErr', 'ProgLines', 'Instr')
foreach ($row in $allSummaryRows) {
    $detect = if ($row.Detect -and $row.Detect.Length -gt 18) { $row.Detect.Substring(0, 18) } else { $row.Detect }
    $decErr = '{0}' -f $(if ($null -eq $row.Pass1DecompileErrors) { '-' } else { $row.Pass1DecompileErrors })
    Write-Host ("{0,-22} {1,-12} {2,-20} {3,-16} {4,-5} {5,-8} {6,12} {7,12}" -f $row.Profile, $row.Strategy, $row.Pass1Outcome, $detect, $row.Pass1Errors, $decErr, $row.Pass1ProgramLines, $row.Pass1Instructions)
}
Write-Host ("Matrice: {0}" -f $OutDir) -ForegroundColor Green
