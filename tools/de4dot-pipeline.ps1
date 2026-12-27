#requires -Version 7.0
[CmdletBinding()]
param(
    [string[]]$Profiles = @(),
    [int]$Passes = 2,
    [int]$TestIterations = 1,
    [int]$ProcessTimeoutSec = 180,
    [string]$OutDir = '',
    [string]$DnSpyConsoleDll = '',
    [string]$DotNet = 'dotnet',
    [string[]]$De4dotArgs = @(),
    [string]$StrategyName = 'default',
    [int]$ThrottleLimit = 1,
    [string]$ObfuscationCacheDir = '',
    [string]$BaselineChecksum = '',
    [switch]$WorkerMode,
    [switch]$BuildConfuser,
    [switch]$BuildDe4dot,
    [switch]$SkipDecompile,
    [switch]$FullDecompile,
    [switch]$SkipObfuscationRun,
    [switch]$NoClean
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$releaseDir = Join-Path $repo 'UnitTest\bin\Release'
$unitTestExe = Join-Path $releaseDir 'UnitTest.exe'
$confuserCli = Join-Path $repo 'Debug\bin\Confuser.CLI.exe'
$de4dotExe = Join-Path $repo 'de4dot\Release\de4dot.exe'
$dnlibDll = Join-Path $repo 'Debug\bin\dnlib.dll'
$profilesFile = Join-Path $PSScriptRoot 'de4dot-profiles.psd1'
$msbuild = 'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe'
$frameworkPathV2 = 'C:\Windows\Microsoft.NET\Framework\v2.0.50727'

if (-not (Test-Path $unitTestExe)) { throw "UnitTest.exe introuvable: $unitTestExe (compile UnitTest en Release)" }
if ([string]::IsNullOrWhiteSpace($OutDir)) { $OutDir = Join-Path $releaseDir 'de4dot-bench' }
if ([string]::IsNullOrWhiteSpace($DnSpyConsoleDll)) {
    $DnSpyConsoleDll = Join-Path $env:USERPROFILE 'Documents\bin\dnSpy.Console.dll'
}
if (-not (Test-Path $DnSpyConsoleDll)) { $SkipDecompile = $true }

function Invoke-BuildConfuser {
    if ((Test-Path $confuserCli) -and -not $BuildConfuser) { return }
    Write-Host '[build] Confuser.CLI...' -ForegroundColor Cyan
    & $msbuild (Join-Path $repo 'Confuser.CLI\Confuser.CLI.csproj') /p:Configuration=Debug /m /v:minimal /nologo
    if ($LASTEXITCODE -ne 0) { throw "Build Confuser.CLI échoué ($LASTEXITCODE)" }
}

function Invoke-BuildDe4dot {
    if ((Test-Path $de4dotExe) -and -not $BuildDe4dot) { return }
    if (-not (Test-Path $frameworkPathV2)) { throw "Runtime .NET 2.0 introuvable: $frameworkPathV2" }
    Write-Host '[build] de4dot fork...' -ForegroundColor Cyan
    $de4 = Join-Path $repo 'de4dot'
    $solDir = $de4.TrimEnd('\') + '\'
    & $msbuild (Join-Path $de4 'de4dot.cui\de4dot.cui.csproj') /p:Configuration=Release /p:Platform=AnyCPU /p:TreatWarningsAsErrors=false "/p:SolutionDir=$solDir" "/p:FrameworkPathOverride=$frameworkPathV2" /m /v:minimal /nologo
    if ($LASTEXITCODE -ne 0) { throw "Build de4dot.cui échoué ($LASTEXITCODE)" }
    $refDir = Join-Path $de4 'de4dot.cui\bin\x86\Release'
    New-Item -ItemType Directory -Path $refDir -Force | Out-Null
    Copy-Item (Join-Path $de4 'Release\bin\de4dot.cui.dll') (Join-Path $refDir 'de4dot.cui.dll') -Force
    & $msbuild (Join-Path $de4 'de4dot\de4dot.csproj') /p:Configuration=Release /p:Platform=x86 /p:TreatWarningsAsErrors=false /p:BuildProjectReferences=false "/p:SolutionDir=$solDir" "/p:FrameworkPathOverride=$frameworkPathV2" /v:minimal /nologo
    if ($LASTEXITCODE -ne 0) { throw "Build de4dot.exe échoué ($LASTEXITCODE)" }
    Remove-Item -Recurse -Force (Join-Path $de4 'de4dot.cui\bin') -ErrorAction SilentlyContinue
}

function Invoke-ProcessCapture {
    param(
        [Parameter(Mandatory)][string]$FilePath,
        [string[]]$ArgumentList = @(),
        [string]$WorkingDirectory = '',
        [int]$TimeoutSec = 120,
        [string]$StandardInput = ''
    )
    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $FilePath
    if (-not [string]::IsNullOrWhiteSpace($WorkingDirectory)) { $psi.WorkingDirectory = $WorkingDirectory }
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    if ($psi.PSObject.Properties['ArgumentList']) {
        foreach ($arg in $ArgumentList) { [void]$psi.ArgumentList.Add([string]$arg) }
    }
    else {
        $quoted = foreach ($arg in $ArgumentList) {
            $s = [string]$arg
            if ($s -match '[\s"]') { '"' + ($s -replace '"', '\"') + '"' } else { $s }
        }
        $psi.Arguments = $quoted -join ' '
    }
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $proc = [System.Diagnostics.Process]::Start($psi)
    try {
        if (-not [string]::IsNullOrEmpty($StandardInput)) { $proc.StandardInput.Write($StandardInput) }
        $proc.StandardInput.Close()
        $outTask = $proc.StandardOutput.ReadToEndAsync()
        $errTask = $proc.StandardError.ReadToEndAsync()
        $exited = $proc.WaitForExit($TimeoutSec * 1000)
        $timedOut = -not $exited
        if ($timedOut) {
            try { $proc.Kill($true) } catch { try { $proc.Kill() } catch { } }
            try { [void]$proc.WaitForExit(5000) } catch { }
        }
        $stdout = ''
        $stderr = ''
        try { $stdout = $outTask.GetAwaiter().GetResult() } catch { }
        try { $stderr = $errTask.GetAwaiter().GetResult() } catch { }
        $exitCode = $null
        if (-not $timedOut) { try { $exitCode = $proc.ExitCode } catch { } }
        return [pscustomobject]@{
            ExitCode = $exitCode
            TimedOut = $timedOut
            StdOut = $stdout
            StdErr = $stderr
            ElapsedMs = [math]::Round($sw.Elapsed.TotalMilliseconds, 1)
        }
    }
    finally {
        $proc.Dispose()
    }
}

function Write-LogFile {
    param([string]$Path, [string]$StdOut, [string]$StdErr)
    $parent = Split-Path -Parent $Path
    if (-not (Test-Path $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
    $text = $StdOut
    if (-not [string]::IsNullOrEmpty($StdErr)) { $text += "`r`n--- STDERR ---`r`n" + $StdErr }
    Set-Content -Path $Path -Value $text -Encoding UTF8
}

function Parse-UnitTestOutput {
    param([string]$Text)
    $result = [ordered]@{
        TestsRun = $null
        TestsPassed = $null
        TestsFailed = $null
        ChecksRun = $null
        ChecksFailed = $null
        Checksum = $null
    }
    $m = [regex]::Match($Text, 'tests\s*:\s*(\d+)\s+run,\s*(\d+)\s+passed,\s*(\d+)\s+failed')
    if ($m.Success) {
        $result.TestsRun = [int]$m.Groups[1].Value
        $result.TestsPassed = [int]$m.Groups[2].Value
        $result.TestsFailed = [int]$m.Groups[3].Value
    }
    $m = [regex]::Match($Text, 'checks\s*:\s*(\d+)\s+run,\s*(\d+)\s+passed,\s*(\d+)\s+failed')
    if ($m.Success) {
        $result.ChecksRun = [int]$m.Groups[1].Value
        $result.ChecksFailed = [int]$m.Groups[3].Value
    }
    $m = [regex]::Match($Text, 'checksum\s*:\s*(0x[0-9A-Fa-f]+)')
    if ($m.Success) { $result.Checksum = $m.Groups[1].Value }
    return [pscustomobject]$result
}

function Invoke-UnitTest {
    param([string]$ExePath, [string]$WorkingDirectory, [int]$TimeoutSec = 180, [string]$LogPath = '')
    if (-not (Test-Path $ExePath)) { return $null }
    $run = Invoke-ProcessCapture -FilePath $ExePath -ArgumentList @('--iterations', [string]$TestIterations) -WorkingDirectory $WorkingDirectory -TimeoutSec $TimeoutSec
    if (-not [string]::IsNullOrEmpty($LogPath)) {
        Write-LogFile -Path $LogPath -StdOut $run.StdOut -StdErr $run.StdErr
    }
    $parsed = Parse-UnitTestOutput $run.StdOut
    return [pscustomobject]@{
        ExitCode = $run.ExitCode
        TimedOut = $run.TimedOut
        ElapsedMs = $run.ElapsedMs
        TestsRun = $parsed.TestsRun
        TestsPassed = $parsed.TestsPassed
        TestsFailed = $parsed.TestsFailed
        ChecksRun = $parsed.ChecksRun
        ChecksFailed = $parsed.ChecksFailed
        Checksum = $parsed.Checksum
        Log = $LogPath
    }
}

if (-not ('DnlibMetrics' -as [type])) {
    Add-Type -Path $dnlibDll
}

function Get-ProgramType {
    param([Parameter(Mandatory)]$Module)
    $types = @($Module.GetTypes())
    foreach ($t in $types) {
        if ($t.FullName -eq 'UnitTest.Program' -or $t.Name -eq 'Program') { return $t }
    }
    $ep = $Module.EntryPoint
    if ($null -eq $ep) { return $null }
    $decl = $ep.DeclaringType
    if ($null -ne $decl -and @($decl.Methods).Count -gt 4) { return $decl }
    if ($ep.HasBody -and $ep.Body) {
        foreach ($ins in $ep.Body.Instructions) {
            if ($ins.OpCode.Code -ne 'Call' -and $ins.OpCode.Code -ne 'Callvirt') { continue }
            $op = $ins.Operand
            if ($op -is [dnlib.DotNet.MethodSpec]) { $op = $op.Method }
            if ($null -eq $op) { continue }
            $dt = $op.DeclaringType
            if ($dt -is [dnlib.DotNet.TypeSpec]) {
                $gi = $dt.TypeSig -as [dnlib.DotNet.GenericInstSig]
                if ($null -ne $gi) { $dt = $gi.GenericType.TypeDefOrRef }
            }
            $td = $dt -as [dnlib.DotNet.TypeDef]
            if ($null -ne $td -and $td.MDToken.Raw -ne $decl.MDToken.Raw -and $td.Module -eq $Module) {
                return $td
            }
        }
    }
    return $decl
}

function Get-BinaryMetrics {
    param([string]$ExePath)
    if (-not (Test-Path $ExePath)) { return $null }
    $module = $null
    try {
        $module = [dnlib.DotNet.ModuleDefMD]::Load($ExePath)
        $typeCount = 0
        $methodCount = 0
        $methodsWithBody = 0
        $instructionCount = 0
        $localCount = 0
        $ehCount = 0
        $filterHandlers = 0
        $faultHandlers = 0
        $finallyHandlers = 0
        $catchHandlers = 0
        $ldstrCount = 0
        $ldstrChars = 0
        $calliCount = 0
        $typedRefCount = 0
        $mkrefanyCount = 0
        $refanytypeCount = 0
        $refanyvalCount = 0
        $constrainedCount = 0
        $jmpCount = 0
        $ldftnCount = 0
        $ldvirtftnCount = 0
        $cpblkCount = 0
        $initblkCount = 0
        $ldobjCount = 0
        $stobjCount = 0
        $sizeofCount = 0
        $modOptCount = 0
        $modReqCount = 0
        $fnPtrCount = 0
        $multiDimArrayFields = 0

        foreach ($type in $module.GetTypes()) {
            $typeCount++
            foreach ($field in $type.Fields) {
                $ft = $field.FieldType
                if ($ft -is [dnlib.DotNet.ArraySig] -and $ft.Rank -gt 1) { $multiDimArrayFields++ }
                if ($ft -is [dnlib.DotNet.FnPtrSig]) { $fnPtrCount++ }
            }
            foreach ($method in $type.Methods) {
                $methodCount++
                if ($method.MethodSig) {
                    $sigs = @($method.MethodSig.RetType) + @($method.MethodSig.Params)
                    foreach ($sig in $sigs) {
                        $cursor = $sig
                        while ($cursor -is [dnlib.DotNet.ModifierSig]) {
                            if ($cursor.IsRequiredModifier) { $modReqCount++ } else { $modOptCount++ }
                            $cursor = $cursor.Next
                        }
                    }
                }
                if (-not $method.HasBody -or $null -eq $method.Body) { continue }
                $methodsWithBody++
                $body = $method.Body
                $instructionCount += $body.Instructions.Count
                $localCount += $body.Variables.Count
                foreach ($local in $body.Variables) {
                    if ($local.Type -is [dnlib.DotNet.FnPtrSig]) { $fnPtrCount++ }
                }
                $ehCount += $body.ExceptionHandlers.Count
                foreach ($handler in $body.ExceptionHandlers) {
                    switch ([string]$handler.HandlerType) {
                        'Filter' { $filterHandlers++ }
                        'Fault' { $faultHandlers++ }
                        'Finally' { $finallyHandlers++ }
                        'Catch' { $catchHandlers++ }
                    }
                }
                foreach ($ins in $body.Instructions) {
                    switch ($ins.OpCode.Code) {
                        'Ldstr' {
                            $ldstrCount++
                            if ($ins.Operand -ne $null) {
                                $s = $ins.Operand.ToString()
                                $ldstrChars += $s.Length
                            }
                        }
                        'Calli' { $calliCount++ }
                        'Mkrefany' { $mkrefanyCount++; $typedRefCount++ }
                        'Refanyval' { $refanyvalCount++; $typedRefCount++ }
                        'Refanytype' { $refanytypeCount++; $typedRefCount++ }
                        'Constrained' { $constrainedCount++ }
                        'Jmp' { $jmpCount++ }
                        'Ldftn' { $ldftnCount++ }
                        'Ldvirtftn' { $ldvirtftnCount++ }
                        'Cpblk' { $cpblkCount++ }
                        'Initblk' { $initblkCount++ }
                        'Ldobj' { $ldobjCount++ }
                        'Stobj' { $stobjCount++ }
                        'Sizeof' { $sizeofCount++ }
                    }
                }
            }
        }

        $programType = Get-ProgramType -Module $module
        $programToken = $null
        $programName = $null
        if ($null -ne $programType) {
            $programToken = ('0x{0:X8}' -f $programType.MDToken.Raw)
            $programName = $programType.FullName
        }

        return [pscustomobject]@{
            FileSize = (Get-Item $ExePath).Length
            Types = $typeCount
            Methods = $methodCount
            MethodsWithBody = $methodsWithBody
            Instructions = $instructionCount
            Locals = $localCount
            ExceptionHandlers = $ehCount
            FilterHandlers = $filterHandlers
            FaultHandlers = $faultHandlers
            FinallyHandlers = $finallyHandlers
            CatchHandlers = $catchHandlers
            Ldstr = $ldstrCount
            LdstrChars = $ldstrChars
            Calli = $calliCount
            TypedRef = $typedRefCount
            Mkrefany = $mkrefanyCount
            Refanytype = $refanytypeCount
            Refanyval = $refanyvalCount
            Constrained = $constrainedCount
            Jmp = $jmpCount
            Ldftn = $ldftnCount
            Ldvirtftn = $ldvirtftnCount
            Cpblk = $cpblkCount
            Initblk = $initblkCount
            Ldobj = $ldobjCount
            Stobj = $stobjCount
            Sizeof = $sizeofCount
            ModOpt = $modOptCount
            ModReq = $modReqCount
            FnPtr = $fnPtrCount
            MultiDimArrayFields = $multiDimArrayFields
            ProgramType = $programName
            ProgramToken = $programToken
        }
    }
    finally {
        if ($null -ne $module) { try { $module.Dispose() } catch { } }
    }
}

function Invoke-DnSpyOnType {
    param([string]$ExePath, [string]$Token, [string]$OutFile, [string]$WorkingDirectory)
    if ($SkipDecompile -or [string]::IsNullOrEmpty($Token)) {
        return [pscustomobject]@{ Success = $false; Skipped = $true; Bytes = 0; Lines = 0; ControlKeywords = 0; KnownNames = 0; DecompileErrors = 0; OutputFile = $null }
    }
    $run = Invoke-ProcessCapture -FilePath $DotNet -ArgumentList @($DnSpyConsoleDll, '--no-color', '--md', $Token, $ExePath) -WorkingDirectory $WorkingDirectory -TimeoutSec $ProcessTimeoutSec
    $text = $run.StdOut
    if (-not [string]::IsNullOrEmpty($run.StdErr)) { $text += "`r`n" + $run.StdErr }
    if (-not [string]::IsNullOrEmpty($OutFile)) {
        $parent = Split-Path -Parent $OutFile
        if (-not (Test-Path $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
        Set-Content -Path $OutFile -Value $text -Encoding UTF8
    }
    $lines = if ([string]::IsNullOrEmpty($text)) { 0 } else { ($text -split "`r?`n").Count }
    $controlKeywords = ([regex]::Matches($text, '\b(if|for|foreach|while|switch|try|catch|return)\b')).Count
    $knownNames = ([regex]::Matches($text, '\b(Program|Main|RegisterTests|StressRunner|StressOptions|TestContext)\b|"Strings\.')).Count
    $decompileErrors = ([regex]::Matches($text, 'An exception occurred when decompiling|DecompilerException')).Count
    $success = ($run.ExitCode -eq 0) -and ($text.Length -gt 0) -and ($decompileErrors -eq 0) -and ($text -notmatch '^\s*dnSpy\.Console\.dll \[options\]')
    return [pscustomobject]@{
        Success = $success
        Skipped = $false
        ExitCode = $run.ExitCode
        TimedOut = $run.TimedOut
        Bytes = $text.Length
        Lines = $lines
        ControlKeywords = $controlKeywords
        KnownNames = $knownNames
        DecompileErrors = $decompileErrors
        OutputFile = $OutFile
    }
}

function Get-De4dotLogSummary {
    param([string]$Text)
    $detected = $null
    $m = [regex]::Match($Text, 'Detected\s+([^\r\n]+?)\s+\(')
    if ($m.Success) { $detected = $m.Groups[1].Value.Trim() }
    $errors = ([regex]::Matches($Text, '(?m)^\s*ERROR:\s*')).Count
    $ignored = 0
    $m = [regex]::Match($Text, 'Ignored\s+(\d+)\s+warnings/errors')
    if ($m.Success) { $ignored = [int]$m.Groups[1].Value }
    return [pscustomobject]@{
        Detected = $detected
        ErrorCount = $errors
        IgnoredWarningsErrors = $ignored
    }
}

function Write-Crproj {
    param([string]$Path, [object[]]$Protections)
    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add('<?xml version="1.0" encoding="utf-8"?>')
    $lines.Add('<project baseDir="." outputDir="out" xmlns="http://confuser.codeplex.com">')
    $lines.Add('  <rule pattern="true" preset="none">')
    foreach ($p in $Protections) {
        $id = [string]$p.id
        $args = $null
        if ($p.ContainsKey('args')) { $args = $p.args }
        if ($null -ne $args -and $args.Count -gt 0) {
            $lines.Add("    <protection id=`"$id`">")
            foreach ($key in $args.Keys) {
                $value = [string]$args[$key]
                $lines.Add("      <argument name=`"$key`" value=`"$value`" />")
            }
            $lines.Add('    </protection>')
        }
        else {
            $lines.Add("    <protection id=`"$id`" />")
        }
    }
    $lines.Add('  </rule>')
    $lines.Add('</project>')
    Set-Content -Path $Path -Value ($lines -join "`r`n") -Encoding UTF8
}

function Get-VariantOutcome {
    param($Exists, $Runtime, $RunOk)
    if (-not $Exists) { return 'no-output' }
    if ($null -eq $Runtime) { return 'no-runtime' }
    if ($Runtime.TimedOut) { return 'timeout' }
    if ($Runtime.ExitCode -ne 0) {
        if ($Runtime.ExitCode -lt 0) { return "crash($($Runtime.ExitCode))" }
        return "exit$($Runtime.ExitCode)"
    }
    if ($null -ne $Runtime.TestsFailed -and $Runtime.TestsFailed -gt 0) { return "tests-fail($($Runtime.TestsFailed))" }
    if (-not $RunOk) { return 'checksum-mismatch' }
    return 'ok'
}

function Get-FlattenedSummaryRow {
    param($ProfileName, $Result)
    $obf = $Result.Obfuscation
    $passes = @($Result.De4dotPasses)
    $p1 = if ($passes.Count -ge 1) { $passes[0] } else { $null }
    $p2 = if ($passes.Count -ge 2) { $passes[1] } else { $null }
    return [pscustomobject]@{
        Profile = $ProfileName
        Strategy = $Result.Strategy
        ObfExit = $obf.CliExitCode
        ObfSize = $obf.Size
        ObfRunExit = $obf.Runtime.ExitCode
        ObfChecksum = $obf.Runtime.Checksum
        ObfRunOk = $obf.Runtime.Ok
        ObfOutcome = Get-VariantOutcome -Exists $obf.Exists -Runtime $obf.Runtime -RunOk $obf.Runtime.Ok
        ObfRuntimeMs = if ($obf.Runtime) { $obf.Runtime.ElapsedMs } else { $null }
        ObfCliMs = $obf.ElapsedMs
        ObfCached = $obf.Cached
        RuntimeOverheadPct = if ($obf.Runtime -and $script:BaselineRuntimeMs -gt 0) { [math]::Round(($obf.Runtime.ElapsedMs - $script:BaselineRuntimeMs) / $script:BaselineRuntimeMs * 100, 2) } else { $null }
        ObfProgramLines = $obf.Decompile.Lines
        ObfProgramBytes = $obf.Decompile.Bytes
        ObfDecompileErrors = $obf.Decompile.DecompileErrors
        ObfLdstr = $obf.Metrics.Ldstr
        ObfInstructions = $obf.Metrics.Instructions
        Detect = $Result.Detect.Detected
        Pass1Exit = if ($p1) { $p1.ExitCode } else { $null }
        Pass1Errors = if ($p1) { $p1.ErrorCount } else { $null }
        Pass1OutputExists = if ($p1) { $p1.OutputExists } else { $false }
        Pass1Size = if ($p1) { $p1.Variant.Size } else { $null }
        Pass1RunExit = if ($p1 -and $p1.Variant.Runtime) { $p1.Variant.Runtime.ExitCode } else { $null }
        Pass1Checksum = if ($p1 -and $p1.Variant.Runtime) { $p1.Variant.Runtime.Checksum } else { $null }
        Pass1RunOk = if ($p1 -and $p1.Variant.Runtime) { $p1.Variant.Runtime.Ok } else { $false }
        Pass1Outcome = if ($p1) { Get-VariantOutcome -Exists $p1.Variant.Exists -Runtime $p1.Variant.Runtime -RunOk $(if ($p1.Variant.Runtime) { $p1.Variant.Runtime.Ok } else { $false }) } else { 'not-run' }
        Pass1ProgramLines = if ($p1 -and $p1.Variant.Decompile) { $p1.Variant.Decompile.Lines } else { $null }
        Pass1ProgramBytes = if ($p1 -and $p1.Variant.Decompile) { $p1.Variant.Decompile.Bytes } else { $null }
        Pass1DecompileErrors = if ($p1 -and $p1.Variant.Decompile) { $p1.Variant.Decompile.DecompileErrors } else { $null }
        Pass1Ldstr = if ($p1 -and $p1.Variant.Metrics) { $p1.Variant.Metrics.Ldstr } else { $null }
        Pass1Instructions = if ($p1 -and $p1.Variant.Metrics) { $p1.Variant.Metrics.Instructions } else { $null }
        Pass2Exit = if ($p2) { $p2.ExitCode } else { $null }
        Pass2Errors = if ($p2) { $p2.ErrorCount } else { $null }
        Pass2OutputExists = if ($p2) { $p2.OutputExists } else { $false }
        Pass2Size = if ($p2) { $p2.Variant.Size } else { $null }
        Pass2RunExit = if ($p2 -and $p2.Variant.Runtime) { $p2.Variant.Runtime.ExitCode } else { $null }
        Pass2Checksum = if ($p2 -and $p2.Variant.Runtime) { $p2.Variant.Runtime.Checksum } else { $null }
        Pass2RunOk = if ($p2 -and $p2.Variant.Runtime) { $p2.Variant.Runtime.Ok } else { $false }
        Pass2Outcome = if ($p2) { Get-VariantOutcome -Exists $p2.Variant.Exists -Runtime $p2.Variant.Runtime -RunOk $(if ($p2.Variant.Runtime) { $p2.Variant.Runtime.Ok } else { $false }) } else { 'not-run' }
        Pass2ProgramLines = if ($p2 -and $p2.Variant.Decompile) { $p2.Variant.Decompile.Lines } else { $null }
        Pass2ProgramBytes = if ($p2 -and $p2.Variant.Decompile) { $p2.Variant.Decompile.Bytes } else { $null }
        Pass2DecompileErrors = if ($p2 -and $p2.Variant.Decompile) { $p2.Variant.Decompile.DecompileErrors } else { $null }
        Pass2Ldstr = if ($p2 -and $p2.Variant.Metrics) { $p2.Variant.Metrics.Ldstr } else { $null }
        Pass2Instructions = if ($p2 -and $p2.Variant.Metrics) { $p2.Variant.Metrics.Instructions } else { $null }
        Error = $Result.Error
    }
}

Invoke-BuildConfuser
Invoke-BuildDe4dot
if (-not (Test-Path $de4dotExe)) { throw "de4dot.exe introuvable: $de4dotExe" }
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null

$allProfiles = Import-PowerShellDataFile $profilesFile
$requestedProfiles = @($Profiles | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$profileNames = if ($requestedProfiles.Count -gt 0) { $requestedProfiles } else { @($allProfiles.Keys | Sort-Object) }
if ($profileNames -contains 'baseline') {
    $profileNames = @('baseline') + @($profileNames | Where-Object { $_ -ne 'baseline' })
}

# Baseline control
if ($WorkerMode -and -not [string]::IsNullOrWhiteSpace($BaselineChecksum)) {
    $baselineChecksum = $BaselineChecksum
}
else {
    $baselineDir = Join-Path $OutDir '_baseline'
    New-Item -ItemType Directory -Path $baselineDir -Force | Out-Null
    $baselineRun = Invoke-UnitTest -ExePath $unitTestExe -WorkingDirectory $releaseDir -TimeoutSec $ProcessTimeoutSec -LogPath (Join-Path $baselineDir 'runtime.log')
    if ($null -eq $baselineRun -or $baselineRun.TestsFailed -ne 0 -or $baselineRun.ExitCode -ne 0) {
        throw "UnitTest baseline échoué (exit=$($baselineRun.ExitCode), testsFailed=$($baselineRun.TestsFailed))"
    }
    $baselineChecksum = $baselineRun.Checksum
    $script:BaselineRuntimeMs = $baselineRun.ElapsedMs
    Write-Host ("[baseline] checksum={0} tests={1} checks={2}" -f $baselineChecksum, $baselineRun.TestsRun, $baselineRun.ChecksRun) -ForegroundColor Green
}

$results = [System.Collections.Generic.List[object]]::new()
$summaryRows = [System.Collections.Generic.List[object]]::new()

if ($ThrottleLimit -gt 1 -and $profileNames.Count -gt 1 -and -not $WorkerMode) {
    Write-Host ("`n[parallel] {0} profils avec ThrottleLimit={1}" -f $profileNames.Count, $ThrottleLimit) -ForegroundColor Cyan
    $pipelinePath = $PSCommandPath
    $profileNames | ForEach-Object -ThrottleLimit $ThrottleLimit -Parallel {
        $profileName = $_
        $childParams = @{
            Profiles = @($profileName)
            OutDir = $using:OutDir
            Passes = $using:Passes
            TestIterations = $using:TestIterations
            ProcessTimeoutSec = $using:ProcessTimeoutSec
            DotNet = $using:DotNet
            StrategyName = $using:StrategyName
            De4dotArgs = $using:De4dotArgs
            ObfuscationCacheDir = $using:ObfuscationCacheDir
            BaselineChecksum = $using:baselineChecksum
            WorkerMode = $true
        }
        if ($using:SkipDecompile) { $childParams.SkipDecompile = $true }
        if ($using:SkipObfuscationRun) { $childParams.SkipObfuscationRun = $true }
        if ($using:NoClean) { $childParams.NoClean = $true }
        $scriptPath = $using:pipelinePath
        & $scriptPath @childParams | Out-Null
    }
    foreach ($profileName in $profileNames) {
        $resultPath = Join-Path $OutDir $profileName 'result.json'
        if (Test-Path $resultPath) {
            $resultObj = Get-Content $resultPath -Raw | ConvertFrom-Json
            $results.Add($resultObj)
            $summaryRows.Add((Get-FlattenedSummaryRow -ProfileName $profileName -Result $resultObj))
        }
        else {
            Write-Warning "[$profileName] result.json introuvable après exécution parallèle"
        }
    }
}
else {
foreach ($profileName in $profileNames) {
    $started = Get-Date
    Write-Host ("`n=== [{0}] {1} ===" -f $profileName, ($allProfiles[$profileName].Description)) -ForegroundColor Yellow
    if (-not $allProfiles.ContainsKey($profileName)) {
        Write-Warning "Profil inconnu: $profileName"
        continue
    }
    $profile = $allProfiles[$profileName]
    $profileDir = Join-Path $OutDir $profileName
    if ((Test-Path $profileDir) -and -not $NoClean) { Remove-Item -Recurse -Force $profileDir }
    New-Item -ItemType Directory -Path $profileDir -Force | Out-Null
    $obfDir = Join-Path $profileDir 'obf'
    $deobfDir = Join-Path $profileDir 'de4dot'
    $decompileDir = Join-Path $profileDir 'decompile'
    New-Item -ItemType Directory -Path $deobfDir -Force | Out-Null

    $profileResult = [ordered]@{
        Profile = $profileName
        Strategy = $StrategyName
        Description = $profile.Description
        StartedAt = $started.ToString('o')
        DurationMs = $null
        Error = $null
        Obfuscation = $null
        Detect = $null
        De4dotPasses = @()
    }

    try {
        # Obfuscation
        $obfCached = $false
        if (@($profile.Protections).Count -eq 0) {
            New-Item -ItemType Directory -Path $obfDir -Force | Out-Null
            $obfExe = Join-Path $obfDir 'UnitTest.exe'
            Copy-Item $unitTestExe $obfExe -Force
            $obfCliExit = 0
            $obfElapsedMs = 0
            $obfLogPath = Join-Path $profileDir 'obfuscate.log'
            Set-Content -Path $obfLogPath -Value 'baseline copy' -Encoding UTF8
        }
        else {
            $crproj = Join-Path $profileDir 'profile.crproj'
            Write-Crproj -Path $crproj -Protections $profile.Protections
            New-Item -ItemType Directory -Path $obfDir -Force | Out-Null
            $obfExe = Join-Path $obfDir 'UnitTest.exe'
            $cacheExe = $null
            if (-not [string]::IsNullOrWhiteSpace($ObfuscationCacheDir)) {
                $crHash = (Get-FileHash -Path $crproj -Algorithm SHA256).Hash
                $srcHash = (Get-FileHash -Path $unitTestExe -Algorithm SHA256).Hash
                $cacheProfileDir = Join-Path $ObfuscationCacheDir $profileName
                $cacheExe = Join-Path $cacheProfileDir ($crHash + '_' + $srcHash + '.exe')
            }
            if ($null -ne $cacheExe -and (Test-Path $cacheExe)) {
                Copy-Item $cacheExe $obfExe -Force
                $obfCliExit = 0
                $obfElapsedMs = 0
                $obfCached = $true
                Set-Content -Path (Join-Path $profileDir 'obfuscate.log') -Value ("cache hit: " + $cacheExe) -Encoding UTF8
            }
            else {
                $obfRun = Invoke-ProcessCapture -FilePath $confuserCli -ArgumentList @('-n', '-o', $obfDir, 'UnitTest.exe', $crproj) -WorkingDirectory $releaseDir -TimeoutSec $ProcessTimeoutSec
                Write-LogFile -Path (Join-Path $profileDir 'obfuscate.log') -StdOut $obfRun.StdOut -StdErr $obfRun.StdErr
                $obfCliExit = $obfRun.ExitCode
                $obfElapsedMs = $obfRun.ElapsedMs
                if ($obfRun.TimedOut) { throw "Confuser.CLI timeout sur $profileName" }
                if ($null -ne $cacheExe -and $obfCliExit -eq 0 -and (Test-Path $obfExe)) {
                    $cacheParent = Split-Path -Parent $cacheExe
                    if (-not (Test-Path $cacheParent)) { New-Item -ItemType Directory -Path $cacheParent -Force | Out-Null }
                    Copy-Item $obfExe $cacheExe -Force
                }
            }
        }

        $obfRuntime = $null
        if (-not $SkipObfuscationRun -and (Test-Path $obfExe)) {
            $obfRuntime = Invoke-UnitTest -ExePath $obfExe -WorkingDirectory $obfDir -TimeoutSec $ProcessTimeoutSec -LogPath (Join-Path $profileDir 'obf-runtime.log')
            if ($null -ne $obfRuntime) {
                $obfRuntime | Add-Member -NotePropertyName Ok -NotePropertyValue (($obfRuntime.ExitCode -eq 0) -and ($obfRuntime.TestsFailed -eq 0) -and ($obfRuntime.Checksum -eq $baselineChecksum)) -Force
            }
        }
        $obfMetrics = if (Test-Path $obfExe) { Get-BinaryMetrics -ExePath $obfExe } else { $null }
        $obfDecompile = Invoke-DnSpyOnType -ExePath $obfExe -Token $(if ($obfMetrics) { $obfMetrics.ProgramToken } else { $null }) -OutFile (Join-Path $decompileDir 'obf-program.cs') -WorkingDirectory $profileDir
        $profileResult.Obfuscation = [pscustomobject]@{
            CliExitCode = $obfCliExit
            ElapsedMs = $obfElapsedMs
            Cached = $obfCached
            Exists = (Test-Path $obfExe)
            Size = if (Test-Path $obfExe) { (Get-Item $obfExe).Length } else { 0 }
            Runtime = $obfRuntime
            Metrics = $obfMetrics
            Decompile = $obfDecompile
        }
        if ($obfCliExit -ne 0 -or -not (Test-Path $obfExe)) {
            Write-Warning "[$profileName] obfuscation échouée (cli=$obfCliExit)"
        }
        elseif ($null -ne $obfRuntime) {
            Write-Host ("  obf: exit={0} ok={1} size={2} checksum={3}" -f $obfRuntime.ExitCode, $obfRuntime.Ok, $profileResult.Obfuscation.Size, $obfRuntime.Checksum) -ForegroundColor $(if ($obfRuntime.Ok) { 'DarkGreen' } else { 'Red' })
        }

        # de4dot detect
        if (Test-Path $obfExe) {
            $detectRun = Invoke-ProcessCapture -FilePath $de4dotExe -ArgumentList @('-d', $obfExe) -WorkingDirectory $profileDir -TimeoutSec $ProcessTimeoutSec
            Write-LogFile -Path (Join-Path $deobfDir 'detect.log') -StdOut $detectRun.StdOut -StdErr $detectRun.StdErr
            $detectSummary = Get-De4dotLogSummary -Text ($detectRun.StdOut + "`r`n" + $detectRun.StdErr)
            $profileResult.Detect = [pscustomobject]@{
                ExitCode = $detectRun.ExitCode
                TimedOut = $detectRun.TimedOut
                ElapsedMs = $detectRun.ElapsedMs
                Detected = $detectSummary.Detected
                ErrorCount = $detectSummary.ErrorCount
                Log = 'de4dot/detect.log'
            }
            Write-Host ("  detect: {0}" -f $detectSummary.Detected) -ForegroundColor DarkCyan
        }

        # de4dot sequential passes
        $currentExe = $obfExe
        $passResults = [System.Collections.Generic.List[object]]::new()
        for ($pass = 1; $pass -le $Passes -and (Test-Path $currentExe); $pass++) {
            $passDir = Join-Path $deobfDir ("pass$pass")
            New-Item -ItemType Directory -Path $passDir -Force | Out-Null
            $passExe = Join-Path $passDir 'UnitTest.exe'
            $passArgList = @('-f', $currentExe, '-o', $passExe) + $De4dotArgs
            $passRun = Invoke-ProcessCapture -FilePath $de4dotExe -ArgumentList $passArgList -WorkingDirectory $passDir -TimeoutSec $ProcessTimeoutSec
            Write-LogFile -Path (Join-Path $passDir 'de4dot.log') -StdOut $passRun.StdOut -StdErr $passRun.StdErr
            $logText = $passRun.StdOut + "`r`n" + $passRun.StdErr
            $logSummary = Get-De4dotLogSummary -Text $logText
            $outputExists = Test-Path $passExe
            $passRuntime = $null
            if ($outputExists) {
                $passRuntime = Invoke-UnitTest -ExePath $passExe -WorkingDirectory $passDir -TimeoutSec $ProcessTimeoutSec -LogPath (Join-Path $passDir 'runtime.log')
                if ($null -ne $passRuntime) {
                    $passRuntime | Add-Member -NotePropertyName Ok -NotePropertyValue (($passRuntime.ExitCode -eq 0) -and ($passRuntime.TestsFailed -eq 0) -and ($passRuntime.Checksum -eq $baselineChecksum)) -Force
                }
            }
            $passMetrics = if ($outputExists) { Get-BinaryMetrics -ExePath $passExe } else { $null }
            $passDecompile = if ($outputExists) {
                Invoke-DnSpyOnType -ExePath $passExe -Token $(if ($passMetrics) { $passMetrics.ProgramToken } else { $null }) -OutFile (Join-Path $decompileDir ("pass$pass-program.cs")) -WorkingDirectory $passDir
            } else {
                [pscustomobject]@{ Success = $false; Skipped = $true; Bytes = 0; Lines = 0; ControlKeywords = 0; KnownNames = 0; OutputFile = $null }
            }
            $passResult = [pscustomobject]@{
                Pass = $pass
                ExitCode = $passRun.ExitCode
                TimedOut = $passRun.TimedOut
                ElapsedMs = $passRun.ElapsedMs
                Detected = $logSummary.Detected
                ErrorCount = $logSummary.ErrorCount
                IgnoredWarningsErrors = $logSummary.IgnoredWarningsErrors
                OutputExists = $outputExists
                Log = "de4dot/pass$pass/de4dot.log"
                Variant = [pscustomobject]@{
                    Exists = $outputExists
                    Size = if ($outputExists) { (Get-Item $passExe).Length } else { 0 }
                    Runtime = $passRuntime
                    Metrics = $passMetrics
                    Decompile = $passDecompile
                }
            }
            $passResults.Add($passResult)
            if ($outputExists) {
                $runInfo = if ($passRuntime) { "run=$($passRuntime.ExitCode) ok=$($passRuntime.Ok) checksum=$($passRuntime.Checksum)" } else { 'run=n/a' }
                Write-Host ("  pass{0}: exit={1} errors={2} size={3} {4} programLines={5}" -f $pass, $passRun.ExitCode, $logSummary.ErrorCount, $passResult.Variant.Size, $runInfo, $passDecompile.Lines) -ForegroundColor DarkYellow
            }
            else {
                Write-Host ("  pass{0}: exit={1} errors={2} NO OUTPUT" -f $pass, $passRun.ExitCode, $logSummary.ErrorCount) -ForegroundColor DarkRed
            }
            $currentExe = $passExe
        }
        $profileResult.De4dotPasses = $passResults.ToArray()
    }
    catch {
        $profileResult.Error = $_.Exception.Message
        Write-Warning "[$profileName] ERREUR: $($_.Exception.Message)"
    }
    finally {
        $profileResult.DurationMs = [math]::Round(((Get-Date) - $started).TotalMilliseconds, 1)
    }

    $resultObj = [pscustomobject]$profileResult
    $results.Add($resultObj)
    Set-Content -Path (Join-Path $profileDir 'result.json') -Value ($resultObj | ConvertTo-Json -Depth 12) -Encoding UTF8
    $summaryRows.Add((Get-FlattenedSummaryRow -ProfileName $profileName -Result $resultObj))
}
}

if ($WorkerMode) { return }

$summaryObject = [pscustomobject]@{
    GeneratedAt = (Get-Date).ToString('o')
    Strategy = $StrategyName
    De4dotArgs = $De4dotArgs
    BaselineChecksum = $baselineChecksum
    BaselineTestsRun = $baselineRun.TestsRun
    BaselineChecksRun = $baselineRun.ChecksRun
    BaselineRuntimeMs = $baselineRun.ElapsedMs
    Passes = $Passes
    Profiles = $results.ToArray()
}
Set-Content -Path (Join-Path $OutDir 'summary.json') -Value ($summaryObject | ConvertTo-Json -Depth 14) -Encoding UTF8
$summaryRows | Export-Csv -Path (Join-Path $OutDir 'summary.csv') -NoTypeInformation -Encoding UTF8

Write-Host "`n=== SUMMARY ===" -ForegroundColor Green
Write-Host ("{0,-20} {1,-16} {2,-18} {3,-18} {4,-5} {5,-18} {6,-5} {7,-7} {8,12} {9,12} {10,12} {11,12}" -f 'Profile', 'Obf', 'Detect', 'P1out', 'P1err', 'P2out', 'P2err', 'DecErr', 'ProgLines', 'Ldstr', 'Instr', 'Size')
foreach ($row in $summaryRows) {
    $obf = $row.ObfOutcome
    $p1run = $row.Pass1Outcome
    $p2run = $row.Pass2Outcome
    $decErr = '{0}/{1}/{2}' -f $(if ($null -eq $row.ObfDecompileErrors) { '-' } else { $row.ObfDecompileErrors }),
        $(if ($null -eq $row.Pass1DecompileErrors) { '-' } else { $row.Pass1DecompileErrors }),
        $(if ($null -eq $row.Pass2DecompileErrors) { '-' } else { $row.Pass2DecompileErrors })
    $lines = '{0}/{1}/{2}' -f $(if ($null -eq $row.ObfProgramLines) { '-' } else { $row.ObfProgramLines }),
        $(if ($null -eq $row.Pass1ProgramLines) { '-' } else { $row.Pass1ProgramLines }),
        $(if ($null -eq $row.Pass2ProgramLines) { '-' } else { $row.Pass2ProgramLines })
    $ldstr = '{0}/{1}/{2}' -f $(if ($null -eq $row.ObfLdstr) { '-' } else { $row.ObfLdstr }),
        $(if ($null -eq $row.Pass1Ldstr) { '-' } else { $row.Pass1Ldstr }),
        $(if ($null -eq $row.Pass2Ldstr) { '-' } else { $row.Pass2Ldstr })
    $instr = '{0}/{1}/{2}' -f $(if ($null -eq $row.ObfInstructions) { '-' } else { $row.ObfInstructions }),
        $(if ($null -eq $row.Pass1Instructions) { '-' } else { $row.Pass1Instructions }),
        $(if ($null -eq $row.Pass2Instructions) { '-' } else { $row.Pass2Instructions })
    $size = '{0}/{1}/{2}' -f $row.ObfSize, $(if ($null -eq $row.Pass1Size) { '-' } else { $row.Pass1Size }), $(if ($null -eq $row.Pass2Size) { '-' } else { $row.Pass2Size })
    $line = '{0,-20} {1,-16} {2,-18} {3,-18} {4,-5} {5,-18} {6,-5} {7,-7} {8,12} {9,12} {10,12} {11,12}' -f $row.Profile, $obf, $row.Detect, $p1run, $row.Pass1Errors, $p2run, $row.Pass2Errors, $decErr, $lines, $ldstr, $instr, $size
    Write-Host $line
}
Write-Host ("Résultats: {0}" -f $OutDir) -ForegroundColor Green
