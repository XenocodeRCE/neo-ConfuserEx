Neo ConfuserEx
--------


Neo ConfuserEx is the successor of [ConfuserEx](https://yck1509.github.io/ConfuserEx/) project, an open source C# obfuscator built on [dnlib 5.0.0](https://github.com/0xd4d/dnlib/) for assembly manipulation. Neo ConfuserEx handles most of the dotnet app, supports all eligible .NET targets (from .NET Framework 2.0 up to .NET 10) on Windows (x86/x64) and provides decent obfuscation on your file. If you have any questions or issues please let me know [there](https://github.com/XenocodeRCE/neo-ConfuserEx/issues). You can download latest official release [here](https://github.com/XenocodeRCE/neo-ConfuserEx/releases) and latest build [here](https://ci.appveyor.com/project/XenocodeRCE/neo-confuserex/build/artifacts).

<p align="center">
  
[![Build status](https://img.shields.io/appveyor/ci/gruntjs/grunt.svg)](https://ci.appveyor.com/project/XenocodeRCE/neo-confuserex/build/artifacts)
![.NET Framework](https://img.shields.io/badge/.NET%20Framework-all%20versions-brightgreen.svg)
![.NET Standard](https://img.shields.io/badge/.NET%20Standard-2.x-brightgreen.svg)
![.NET Core / .NET](https://img.shields.io/badge/.NET%20Core%20%26%20.NET-3.1%20%7C%205--10-brightgreen.svg)

</p>

Documentation
--------

Please have a look at our [WIKI](https://github.com/XenocodeRCE/neo-ConfuserEx/wiki) page where each of our protection got a clear introduction and explanation about its functionnality.

Obfuscation Features
--------

| Feature | Status |
|---------|:------:|
| Symbol renaming (Support WPF/BAML) | ✅ |
| Protection against **debuggers/profilers** | ☑️ Legacy, opt-in |
| Protection against **memory dumping** | ☑️ Legacy, opt-in |
| Protection against **tampering (method encryption)** | ✅ |
| **Signed build integrity** / JIT anti-tamper fusion | ✅ |
| **Control flow** obfuscation | ✅ |
| **Constant/resources** encryption | ✅ |
| **Reference hiding** proxies | ✅ |
| **Type scrambler** obfuscation | ✅ |
| Disable **decompilers** | ✅ |
| **Embedding dependency** | ✅ |
| **Compressing output** | ✅ |
| Extensible plugin API | ✅ |


Usage
-----
`Confuser.CLI <path to project file>`

The project file is a ConfuserEx Project: either the legacy XML format (`*.crproj`) or the modern JSON format (`*.json` / `*.crjson`). Both map to the same project model; the CLI detects the format from the extension. The JSON format additionally supports an `analysis` section (`enabled`, `optimize`, `preset`, `weights`, `budgets`). The format of project files can be found in `docs\ProjectFormat.md` and the JSON schema in `docs\confuser-project.schema.json`.

The CLI is available for both runtimes:

* .NET Framework 4.x: `Release\bin\Confuser.CLI.exe`
* .NET 10: `Release\bin\net10.0\Confuser.CLI.exe`

For modern .NET inputs, pass the managed `.dll` (the `.exe` produced by the SDK is a native apphost).

Before protecting, Confuser runs a static analysis pass that logs predicted size/build/startup/risk estimates and detected protection interactions. Add `-optimize` (optionally with `-optimize-preset=minimum|normal|aggressive|maximum`) to let the selected preset automatically exclude or relax expensive protections on likely hot or risky methods. Explicit per-method/type markings (`[Obfuscation(...)]` attributes or specific rule patterns) always take precedence and are never altered by the optimizer.

`constants` supports chunked lazy decoding (`lazy=true`, default; `lazy=false` keeps the legacy blob), `partitionCount` (1–16 chunks), `mode=normal|dynamic|inline` (`inline` reconstructs eligible string/int/long constants at the use-site), `elements=all` (Strings + Numbers + Primitive + Initializers) and `hashEquals=true` (default; rewrites literal `==`/`!=`/`String.Equals` comparisons to a keyed 64-bit hash comparison). The legacy `x86` mode remains available but is deprecated.

`ctrl flow` defaults to `type=flatten` (control flow v2): an encrypted `Int64` state machine keyed by a runtime module secret, dynamic opaque predicates, shuffled states/statements and unreachable junk blocks, while preserving safe exception regions. Use `type=legacy` (or `switch`/`jump`) for the previous manglers; `predicate` only applies to those legacy modes and `predicate=x86` is deprecated.

`ref proxy` defaults to `mode=token` (reference proxy v2, alias `mode=v2`): a per-module slot table with generated direct/delegate invokers per signature as needed, call sites passing an arithmetically encoded slot index, and target method/type tokens resolved at runtime from an encoded table initialized by a generated holder type. Call sites contain no `MemberRef` to the real target; static/non-virtual slots use cached function pointers with `calli` (no delegate overhead) while virtual, constructor and `typeErasure` slots use cached delegates.

`api hide` replaces visible P/Invoke imports with managed wrappers and encrypted DLL/entry names resolved lazily at runtime (`NativeLibrary` on modern .NET, in-memory dynamic `LoadLibraryA`/`GetProcAddress` on .NET Framework). Wrappers reuse the original marshalling metadata, calling convention, charset and `SetLastError` semantics, and no `ImplMap` remains in the protected module. P/Invoke methods on generic types/methods and vararg signatures are left untouched.

`code splitting` fragments eligible methods into short random-named helpers chained through obfuscated proxies, lifting arguments, locals and return values into a generated nested state type and mixing dummy parameters/constants into helper signatures. Unsafe shapes (constructors, generics, by-ref/pointer/pinned locals, synchronized/native methods, async/iterator state machines) are skipped automatically. `mode=mild`/`mode=strong` remain available as legacy modes; legacy encodings `normal`/`expression` are superseded by token indirection in `token` mode, and `encoding=x86` is deprecated.

`anti tamper` supports `mode=auto|normal|jit` (`auto` by default): JIT mode is selected on CoreCLR/.NET 5+ and .NET Framework 2.0/3.5 DLLs, Normal otherwise. The old `anti` mode and its anti-debug coupling were removed (`mode=anti` maps to `normal` with a deprecation warning). Mixed-mode and ReadyToRun modules are reported; single-file bundles and NativeAOT/native images are rejected by the global input guards.

`integrity` signs a build manifest (`CONFUSER_INTEGRITY_KEY_PATH` points to an RSA XML or PEM private key) covering embedded resources, per-method raw IL bodies and a PE image digest of the final module, using `checkMode=startup` by default (`manual` remains available for licensing/activation). Failure reactions are `reaction=failfast|exit|corrupt|callback`; `callback` invokes a `static void Method(int status)` resolved from `callback=Namespace.Type::Method` (or `Namespace.Type.Method`). When enabled together, `integrity` and `anti tamper` fuse into signed anti-tamper: the signed manifest provides the derived key mixed into the anti-tamper section key, the JIT hook verifies the manifest before installation, and each decrypted method body is authenticated against its signed digest before JIT compilation. The integrity runtime is fail-closed: verdict helpers are no longer `static bool` gates, NOPing `EnsureManifest`, `Verify` or `Enforce` fails closed, and in fused mode the JIT hook also rejects any non-stub module method (helpers, `Verify`, `Enforce`, `.cctor`) whose IL digest is not in the signed allow-list. Standalone `integrity` additionally embeds a PE-image digest, but as a purely managed layer it cannot resist an attacker who rewrites the protection logic itself (for example by patching the module `.cctor`); use `anti tamper` fusion when startup tamper resistance is required.

The legacy WPF GUI (`ConfuserEx.exe`) is excluded from the SDK build and has not been revamped yet; use the CLI for now.

Known limitations
--------

- Windows x86/x64 only: ARM64, Linux, macOS and Mono are not supported.
- Inputs must be individual managed IL assemblies: `.NET` single-file bundles and NativeAOT/native images are rejected with a clear error (protect the managed assemblies before bundling). ReadyToRun images are rewritten as IL-only outputs and native R2R code is discarded with a warning.
- `anti debug` and `anti dump` are legacy opt-in protections (not part of presets). `anti debug mode=antinet` and `x86` modes (`constants mode=x86`, `ctrl flow predicate=x86`, `ref proxy encoding=x86`) are deprecated.
- `integrity` requires `CONFUSER_INTEGRITY_KEY_PATH` at build time and verifies the module file/PE image at runtime, so modules loaded only from memory (empty `Assembly.Location`) cannot be verified; single-file bundles are rejected at input.
- `anti tamper` `mode=anti` is removed from the implementation and only kept as a deprecated alias for `normal`.
- The WPF GUI awaits its revamp and is not part of the `dotnet build` solution pipeline.

Building
--------
See [BUILDING.md](BUILDING.md) for SDK build instructions, CI usage and the protection matrix test suite.

Bug Report
----------
See the [Issues Report](https://github.com/XenocodeRCE/neo-ConfuserEx/issues) section of this repository.


License
-------
See LICENSE file for details.

Credits
-------
**[yck1509](https://github.com/yck1509)** the one and only, original coder of [ConfuserEx](https://yck1509.github.io/ConfuserEx/)

**[0xd4d](https://github.com/0xd4d)** for his awesome work and extensive knowledge!  

Members of **[Black Storm Forum](http://board.b-at-s.info/)** for their help!
