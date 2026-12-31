# Changelog

## 2.0.1 — Analysis service, preset optimizer and JSON projects (2026-12-31)

### Added
- New `Confuser.Analysis` service (`IAnalysisService` / `AnalysisService`) in `Confuser.Core.Services`: extracts deterministic `MethodFeatureVector` and `AssemblyFeatureVector` data (IL size, CFG/basic blocks/cyclomatic complexity, branches/switches/loops, exception nesting, calls/reflection/allocation sites, constants/strings, hot-path likelihood, P/Invoke/unsafe patterns, resources, WPF/WinForms, target framework, ReadyToRun/PDB/strong-name) and exposes a multi-dimensional theoretical cost model per method and per module (`ProtectionCostEstimate`: output size, build time, startup/steady-state overhead, allocations, compatibility/runtime risks, diagnostic impact, obfuscation benefit, confidence and explained reasons). Includes built-in estimators for `rename`, `constants`, `ctrl flow`, `ref proxy`, `resources`, `anti tamper`, `invalid metadata`, `anti debug`, `anti dump`, `integrity`, `typescramble` and `compressor`, plus `IProtectionCostEstimator` registration for protection plugins and `ModuleCostReport` aggregation. All values are static estimates, not measurements.
- Protection plan analysis: `ProtectionPlan`/`ProtectionPlanReport` aggregate individual estimates, built-in `IProtectionInteractionEstimator` rules (control flow × anti-tamper, constants × ref proxy, control flow × ref proxy/constants, resources × compressor, rename × resources/WPF, anti-tamper × integrity, typescramble × rename) apply multipliers and risk adjustments, `AnalysisBudget` / `EvaluateBudgets` check release budgets (`CFXB1001`–`CFXB1005`), and `Advise` computes utility-based method/module recommendations from user weights (`AnalysisWeights`).
- Protection runs now execute the static analysis pass before the protection pipeline and log a per-module summary (features, protection plan, predicted size/build/startup/steady-state/allocations, risks/benefit/confidence, detected interactions and highest-risk methods). The pass is estimate-only and never modifies modules; it can be disabled with `Confuser.CLI -no-analysis` or `ConfuserParameters.EnableAnalysis = false`.
- Preset-coupled automatic optimization (`ProtectionOptimizationPolicy`, `OptimizePlan`): `Minimum`, `Normal`, `Aggressive` and `Maximum` presets map to optimization policies (utility weights, compatibility/runtime risk limits, relaxed control-flow intensity thresholds). When optimization is enabled, the engine turns the analysis into per-method actions — targeted exclusion of runtime-heavy protections (`ctrl flow`, `constants`, `ref proxy`, `anti tamper`) or reduction of control-flow intensity on hot/async/iterator/exception-heavy/large methods — and applies them to the marked `ProtectionSettings` before the pipeline runs. Enabled with `Confuser.CLI -optimize` (preset inferred from the rule preset or enabled protections) or `-optimize-preset=minimum|normal|aggressive|maximum`; programmatically via `ConfuserParameters.EnableOptimization` / `OptimizationPreset`.
- The preset optimizer gives the user the final word: methods/types explicitly configured through `[Obfuscation(...)]` attributes or non-match-all rule patterns are flagged during marking (`ProtectionAnnotations.UserExplicitSettings`) and are never excluded or retuned automatically; only global match-all configuration remains optimizable.
- JSON project format (`.json` / `.crjson`) added as a first-class alternative to XML `.crproj`: strict JSON parser/writer (`ConfuserProjectJson`) mapping to the same `ConfuserProject` model, CLI auto-detection for both full projects and rule templates, optional `analysis` section (`enabled`, `optimize`, `preset`, `weights`, `budgets`) mapped to `ConfuserParameters` and consumed by the pre-protection analysis/optimizer/budget logging, JSON schema at `docs\confuser-project.schema.json` and format documentation in `docs\ProjectFormat.md`. XML projects remain fully supported.

## 2.0.0 — Modern framework support (2026-12-31)

### Added
- Target framework detection (`TargetFrameworkAttribute` with metadata fallback) and reference/runtime assembly resolution for .NET Core / .NET 5+ and .NET Standard, sourced from installed dotnet `packs`/`shared` folders and the NuGet cache.
- Target support for .NET Framework 4.8/4.8.1 and modern .NET (Core 3.1, 5 → 10) at the load/modify/write level.
- Tool projects converted to SDK-style multi-targeting (`Confuser.Core` and protections/CLI `net40;net10.0`, `dnlib` 5.0.0 with `netstandard2.0;net35;net45;net10.0`, `Confuser.Runtime` `net20`). The CLI builds and runs on .NET 10 as well as .NET Framework 4.x.
- dnlib upgraded from the old 1.5.0 fork to upstream [dnlib 5.0.0](https://github.com/0xd4d/dnlib) (submodule URL updated to `0xd4d/dnlib`). Code adapted to the new API: `DataReader`/`DataReaderFactory`, `Metadata` writer renames, `ImportMapper`, `ModuleWriterOptions.WriterEvent`, `DataWriter`-based chunks and read-only metadata rows.
- Protection matrix test suite (`UnitTest\ProtectionMatrix` + `UnitTest\Samples\Matrix{Cli,Lib,LibHost,Wpf,NetStandardHost}`): builds CLI, DLL, WPF and .NET Standard 2.0 library (hosted by .NET Framework 4.6.1+ and modern .NET) samples for the whole .NET Framework family (`net20`, `net35`, `net40`, `net45`, `net451`, `net452`, `net46`, `net461`, `net462`, `net47`, `net471`, `net472`, `net48`, `net481`) plus `net8.0`/`net10.0` (WPF from `net40`, .NET Standard hosts from `net461`), protects each one with every protection (individually and combined, including `anti tamper jit` and `combo jit`) and verifies the protected program produces byte-identical output (55 app/framework combinations × 10 scenarios = 550 scenarios, none skipped). Each scenario uses a deterministic seed so failures are reproducible.
- `UnitTest` and `UnitTest\Confuser.Testing` migrated to SDK-style .NET 10.
- The sample corpus (`UnitTest\Samples\BasicFlow`, `ExceptionFlow`, `Constants`, `KoiVmSample`) converted to SDK-style `net461` projects (output layout preserved).
- Build automation migrated from MSBuild + `/p:TargetFrameworkRootPath` to the .NET SDK: `appveyor.yml`, `tools/ci-pipeline.ps1` (new `protection-matrix` stage), `tools/Run-V1Matrix.ps1`, `tools/run-koi-tests.ps1`, `tools/stage-confuser-dependencies.ps1`, `tools/Verify-V1Gates.ps1`, `tools/ci-quality-gates.ps1`, `tools/Compare-Structure.ps1`. Scripts resolve the repository root from their own location.
- `Confuser2.sln` now includes `ProtectionMatrix`, `KoiVmSample` and the `Matrix*` samples, and builds with `dotnet build` (the legacy WPF GUI project stays loaded but is excluded from the default solution build until its revamp).
- Zero-warning SDK build: obsolete dnlib 5 helper names replaced (`ResolveThrow` → `ResolveOrThrow`, `ResolveTypeDefThrow` → `ResolveTypeDefOrThrow`, `ResolveMethodThrow` → `ResolveMethodOrThrow`, `ResolveFieldThrow` → `ResolveFieldOrThrow`, `FindReflectionThrow` → `FindReflectionOrThrow`, `GetBaseTypeThrow` → `GetBaseTypeOrThrow`, `ParseAsTypeSigReflectionThrow` → `ParseAsTypeSigReflectionOrThrow`), `MethodDef.Signature`/`FieldDef.Signature` → `MethodSig`/`FieldSig`, `ModuleDefMD.Load(Module)` → `LoadUnsafe`, `SHA1Managed`/`SHA256Managed` → `SHA1.Create()`/`SHA256.Create()`, and the intentional legacy APIs (Windows-only registry/console, `RijndaelManaged`, `Uri.EscapeUriString`, `X509Certificate2`, NDesk.Options serialization) are suppressed with documented `NoWarn` entries.
- Shared `Build/Version.targets` for generating `GlobalAssemblyInfo.cs`.
- License and copyright updated for the modernized project: `LICENSE` keeps the original MIT notice (`Copyright (c) 2014 yck1509`) and adds a `Neo ConfuserEx — Copyright (c) 2026 XenocodeRCE` block; assembly metadata (`GlobalAssemblyInfo.Template.cs`, CLI banner, `UnitTest\Properties\AssemblyInfo.cs`) now reports XenocodeRCE / `Copyright (C) Ki 2014 - XenocodeRCE 2026`.

### Removed
- Old release snapshot directory `dist/ConfuserEx-1.0.0-rc1` (2 MB of tracked binaries) and the stale local dnlib fork patch stash.
- Obsolete Visual Studio 2010 / Mono solution `Confuser2.mono.sln`.
- `anti ildasm` protection (`Ki.AntiILDasm`): it only added the obsolete `SuppressIldasmAttribute` module attribute, which modern IL disassemblers ignore.
- `.vscode/` and `/dist/` are now ignored by git.

### Fixed
- Framework facade redirects are no longer applied to modern .NET modules during assembly resolution.
- Removed a spurious `"."` appended to `BaseDirectory` that broke relative output path computation on modern .NET.
- `RuntimeHelpers.InitializeArray` references are now created from the target module's corlib instead of the tool runtime (previously a tool running on modern .NET could leak `System.Private.CoreLib` into .NET Framework outputs).
- Runtime helper types injected into `<Module>` are now promoted to module-level types instead of being nested. This fixes `BadImageFormatException: Enclosing type(s) not found` on the .NET 10 runtime when injected helpers (e.g. the LZMA decompressor used by `constants`) contain their own nested types.
- `.NET` reference-pack facades (e.g. `mscorlib.dll` / `System.dll` referencing `System.Runtime, Version=0.0.0.0`) are now detected as modern .NET during assembly resolution.
- Assembly framework detection no longer reads custom attributes while resolving, avoiding dnlib 5's non-recursive lazy-list lock (`Recursive locks aren't supported`).
- WPF BAML analysis now resolves known WPF types from the target runtime/reference-pack assemblies on modern .NET instead of the .NET Framework 4.0 GAC assemblies (fixes `Could not resolve type: System.String (mscorlib, Version=4.0.0.0)` and makes `rename`, `resources`, `ctrl flow`, etc. work on .NET 8/10 WPF apps).
- Control flow protection clears method PDB scopes after reordering instructions, avoiding dnlib 5 `PDB scope's end instruction is before its start instruction` writer errors.
- Anti-tamper modes add their new PE sections through `ModuleWriterBase.AddSection` so `.reloc` remains the last section (fixes `Reloc section must be the last section`).
- Anti-tamper defaults to JIT mode for .NET Framework 2.0/3.5 libraries: the CLR 2.0 JIT reads callee method headers before running the module initializer, so the section-encrypting Normal/Anti modes produced `BadImageFormatException: Bad IL range` for CLR 2.x DLLs.
- Anti-tamper JIT mode (`mode=JIT`) rewritten so it actually works across all supported frameworks instead of only older .NET Framework 4.x x64:
  - Protected methods keep their original metadata (locals signature, exception handler table, max stack, `initlocals`) in the method header while the IL code is stubbed with NOP padding and an 18-byte marker (`ldc.i8 magic; pop; ldc.i4 id; pop; ldnull; throw`). Only `ILCode` and `ILCodeSize` are patched at JIT time, which are at fixed offsets in `CORINFO_METHOD_INFO` on every runtime.
  - Method bodies are indexed and encrypted by sequential id instead of metadata token, so no `getMethodDefFromMethod`/vtable COM layout probing is needed.
  - .NET Framework (CLR 2.0 to 4.8.1, x86 and x64): hooks `compileMethod` through a `StdCall` reverse P/Invoke delegate on `mscorjit.dll`/`clrjit.dll`; all hook-path methods are pre-JITted so re-entrant compilation (e.g. .NET Framework running `beforefieldinit` class constructors during JIT) still decrypts protected methods.
  - Modern .NET (CoreCLR, .NET 5 → 10): loads `clrjit.dll` from the runtime directory and hooks `compileMethod` with an `[UnmanagedCallersOnly(CallConvs = [CallConvThiscall])]` entry point injected by the protection (a managed reverse P/Invoke hook overflows the stack when called from CoreCLR's JIT on .NET 10). Verified on x86 as well as x64 CoreCLR (x86 `compileMethod` requires `ThisCall`, so the injected delegate keeps its `[UnmanagedFunctionPointer]` attribute).
  - .NET Core 3.0/3.1 (which has no `UnmanagedCallersOnlyAttribute`): hooks `compileMethod` with the native entry point of a pre-JITted managed method, since a reverse P/Invoke delegate overflows the stack when called from CoreCLR's JIT.
  - Covered by the protection matrix for CLI, DLL, WPF and .NET Standard 2.0 samples on every framework, plus manual validation on 32-bit CLR 2.0, 32-bit .NET Framework 4.8, 32-bit .NET 10, .NET 7 and .NET Core 3.1.
- .NET Core 3.x modules are now resolved against their own reference pack: framework inference maps `System.Runtime` 4.2.x to .NET Core 3.x (instead of a bogus .NET 4.2) and `TargetFrameworkLocator` also probes NuGet global-package reference packs (e.g. `microsoft.netcore.app.ref\3.1.0\ref\netcoreapp3.1`) instead of falling back to .NET Framework GAC facades.
- `.NET Standard 2.0` modules now resolve against the .NET Standard 2.0 reference assembly (from the NuGet `netstandard.library` package or the SDK's bundled `sdk\<version>\ref` copy) instead of the installed `netstandard` 2.1 facade. Combined with `ImporterOptions.TryToUseExistingAssemblyRefs` in reference proxy, protected `.NET Standard 2.0` libraries no longer emit `netstandard, Version=2.1.0.0` type references and now run on .NET Framework 4.6.1+ hosts (the corresponding protection-matrix skip was removed).
- Runtime injection (`InjectHelper`) now copies custom attributes (with their constructor and named arguments) for injected types, methods and fields instead of dropping them. Injected runtime delegates such as `compileMethodThis` previously lost `[UnmanagedFunctionPointer(CallingConvention.ThisCall)]`, which broke anti-tamper JIT on 32-bit CoreCLR.
- `UpdateVersion` now targets `net40` (runs on modern Windows without CLR 2.0) and writes idempotently.

## 1.0.0-rc1 — Core Protections (2026-07-27)

### Added
- Deterministic renaming: same seed + same input = bit-identical output (b43319f)
- V1 release matrix: 3 profiles × 5 seeds × 3 samples = 45 combinations
- V1 gate verification: behavior, reproducibility, structural diversity, secrets, budget
- CI pipeline with 9 stages: build, unit-tests, build-corpus, behavior-tests, reproducibility, structural-diversity, integrity-corruption, koivm-selective, quality-gates
- Build profiles: balanced, strong, critical
- Lab evaluation pipeline: 5 deobfuscation tools, isolated execution, output inspection

### Changed
- RandomService.GetRandomGenerator clones seed array to prevent mutation across phases
- CLI `-o` mode propagates `seed` attribute from template CRPROJ
- RenamePhase sorts candidates canonically before shuffle
- ExportMapPhase writes sorted symbol map entries
- Profile budgets revised: balanced 5.5×, strong 8.5×, critical 10.0×

### Known Limitations
- Signed integrity (feat/signed-integrity) not merged
- KoiVM selective virtualization not included
- KoiVmSample not executed in this RC
- Size ratios exceed initial budgets (see release-summary.json for justification)
