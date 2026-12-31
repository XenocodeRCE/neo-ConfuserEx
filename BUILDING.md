# Building ConfuserEx

## Prerequisites

- .NET SDK 10.0 or later (for the SDK-style multi-targeting projects)
- Optional: Visual Studio 2022 for the WPF GUI (`ConfuserEx`, legacy non-SDK project awaiting its revamp)

Every SDK-style project (`dnlib`, `Confuser.Core`, `Confuser.DynCipher`, `Confuser.Renamer`, `Confuser.Protections`, `Confuser.CLI`, `Confuser.Runtime`, `Build/UpdateVersion`, `UnitTest`, `Confuser.Testing`, `ProtectionMatrix` and all `UnitTest\Samples` projects) automatically references `Microsoft.NETFramework.ReferenceAssemblies` for its .NET Framework target frameworks, so no Visual Studio targeting pack or `TargetFrameworkRootPath` is required.

## Build

```powershell
# Whole solution (SDK projects; the legacy WPF GUI is excluded from the default build)
dotnet build .\Confuser2.sln -c Release

# Or just the CLI
dotnet build .\Confuser.CLI\Confuser.CLI.csproj -c Release
```

This builds both tool runtimes:

- .NET Framework 4.x: `Release\bin\Confuser.CLI.exe`
- .NET 10: `Release\bin\net10.0\Confuser.CLI.exe`

The unit-test projects (`UnitTest`, `UnitTest\Confuser.Testing`) target .NET 10 as well:

```powershell
dotnet build .\UnitTest\Confuser.Testing\Confuser.Testing.csproj -c Release
.\UnitTest\Confuser.Testing\bin\Release\Confuser.Testing.exe --self-test
```

The obfuscation sample corpus (`UnitTest\Samples`, .NET Framework 4.6.1) is SDK-style as well and builds with `dotnet build`:

```powershell
dotnet build .\UnitTest\Samples\BasicFlow\BasicFlow.csproj -c Release
.\UnitTest\Samples\BasicFlow\bin\Release\BasicFlow.exe   # RESULT:PASS
```

The WPF GUI (`ConfuserEx`) is the last legacy project: it still uses the old `.NET Framework` project format and `packages.config`, so it is not built by `dotnet build` and is left out of the SDK-only pipelines until it is reworked.

## Protection matrix tests

`UnitTest\ProtectionMatrix` verifies end to end that every protection preserves program behavior for
each supported application type and target framework. It builds the `MatrixCli`, `MatrixLibHost`
(DLL), `MatrixWpf` and `MatrixNetStandardHost` (.NET Standard 2.0 library hosted by the target
framework) samples for the whole .NET Framework family (`net20`, `net35`, `net40`, `net45`, `net451`,
`net452`, `net46`, `net461`, `net462`, `net47`, `net471`, `net472`, `net48`, `net481`) and modern
.NET (`net8.0`, `net10.0`), protects them with `Confuser.CLI` and compares the output of the
protected program with the unprotected baseline.

Protections covered: `rename`, `constants`, `ctrl flow`, `ref proxy`, `resources`, `anti tamper`
(default mode), `anti tamper jit` (`mode=JIT`), `invalid metadata`, `combo` and `combo jit` (all
protections with anti-tamper in JIT mode).

Notes:

- `.NET Framework 3.0` (`net30`) has no SDK reference assemblies; it shares the CLR 2.0 runtime and
  WPF 3.0 API surface covered by `net35`.
- WPF samples target `net40` → `net481` and `net8.0-windows` / `net10.0-windows`. `net20` has no
  WPF and the modern SDK cannot markup-compile `net35` WPF, so `wpf/net20` and `wpf/net35` are
  reported as skipped.
- The .NET Standard 2.0 sample is hosted by .NET Framework 4.6.1+ and modern .NET; earlier
  frameworks are skipped (`netstandard` app type).

```powershell
dotnet build .\Confuser.CLI\Confuser.CLI.csproj -c Release
dotnet build .\UnitTest\ProtectionMatrix\ProtectionMatrix.csproj -c Release

# Full matrix: 16 frameworks x 4 app types x 10 protection scenarios
.\UnitTest\ProtectionMatrix\bin\Release\ProtectionMatrix.exe

# Faster subsets
.\UnitTest\ProtectionMatrix\bin\Release\ProtectionMatrix.exe --frameworks net10.0 --app-types cli,dll
.\UnitTest\ProtectionMatrix\bin\Release\ProtectionMatrix.exe --frameworks "net20,net35,net481" --app-types cli,dll
.\UnitTest\ProtectionMatrix\bin\Release\ProtectionMatrix.exe --frameworks net48 --app-types wpf --protections "rename,resources"
.\UnitTest\ProtectionMatrix\bin\Release\ProtectionMatrix.exe --frameworks net48,net10.0 --app-types cli,dll,wpf,netstandard --protections "anti tamper jit,combo jit"
```

Requirements:

- .NET 10 SDK (missing .NET Framework reference assemblies are restored from NuGet on first run).
- .NET Framework 4.8 runtime for the `net40` → `net481` samples.
- .NET Framework 2.0/3.5 (CLR 2.0) runtime for the `net20`/`net35` samples. When CLR 2.0 is missing,
  the runner retries them on the installed CLR 4.x runtime with a `supportedRuntime` config.
- .NET 8 and .NET 10 runtimes, including the Windows Desktop runtime for the WPF samples.

The matrix exits with code `0` only when every scenario passes. Use `--help` for the available
options (`--protections`, `--jobs`, `--work-dir`, `--keep-temp`, ...). Logs and working files are
kept per scenario when `--keep-temp` is passed.

A full run builds dozens of samples and executes 550 protect/compare scenarios; it takes about an
hour and a half on a developer machine, so prefer `--frameworks` / `--app-types` / `--protections`
subsets while iterating.

## CI and automation

The scripts under `tools/` use the .NET SDK (`dotnet build`) and resolve the repository root from
their own location, so they run without arguments:

- `appveyor.yml` builds `Confuser.CLI`, `Confuser.Testing` and `ProtectionMatrix`, runs the
  `Confuser.Testing --self-test` suite and a `net48`/`net10.0` protection-matrix subset.
- `tools/ci-pipeline.ps1` — local pipeline: build, unit tests, corpus, behavior, reproducibility,
  integrity, KoiVM selection, protection matrix and quality gates.
- `tools/Run-V1Matrix.ps1` — V1 seed/profile matrix against the `UnitTest\Samples` corpus.
- `tools/stage-confuser-dependencies.ps1`, `tools/run-koi-tests.ps1` and `tools/build-koi.ps1` —
  integration with the external KoiVM repository (KoiVM still builds with MSBuild).

## Running

```powershell
# .NET Framework 4.x
.\Release\bin\Confuser.CLI.exe -n -o <output-dir> <input.exe> <profile.crproj>

# .NET 10
.\Release\bin\net10.0\Confuser.CLI.exe -n -o <output-dir> <input.dll> <profile.crproj>
```

For modern .NET inputs pass the managed `.dll` (the `.exe` produced by the SDK is a native apphost).

### Deterministic builds

Add a `seed` attribute to your `.crproj` file:

```xml
<project outputDir="..\Release" baseDir="." seed="my-stable-seed" xmlns="...">
```

Then use the `-o` flag to specify an explicit output directory.
