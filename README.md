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
| Protection against **debuggers/profilers** | ✅ |
| Protection against **memory dumping** | ✅ |
| Protection against **tampering (method encryption)** | ✅ |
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

The legacy WPF GUI (`ConfuserEx.exe`) is excluded from the SDK build and has not been revamped yet; use the CLI for now.

Known limitations
--------

- Windows x86/x64 only: ARM64, Linux, macOS and Mono are not supported.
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
