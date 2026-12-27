Neo ConfuserEx
--------


Neo ConfuserEx is the successor of [ConfuserEx](https://yck1509.github.io/ConfuserEx/) project, an open source C# obfuscator which uses its own fork of [dnlib](https://github.com/0xd4d/dnlib/) for assembly manipulation. Neo ConfuserEx handles most of the dotnet app, supports all elligible .NET Frameworks and provide decent obfuscation on your file. If you have any questions or issues please let me know [there](https://github.com/XenocodeRCE/neo-ConfuserEx/issues). You can download latest official release [here](https://github.com/XenocodeRCE/neo-ConfuserEx/releases) and latest build [here](https://ci.appveyor.com/project/XenocodeRCE/neo-confuserex/build/artifacts).

<p align="center">
  
[![Build status](https://img.shields.io/appveyor/ci/gruntjs/grunt.svg)](https://ci.appveyor.com/project/XenocodeRCE/neo-confuserex/build/artifacts)

</p>

Documentation
--------

Please have a look at our [WIKI](https://github.com/XenocodeRCE/neo-ConfuserEx/wiki) page where each of our protection got a clear introduction and explanation about its functionnality.

Obfuscation Features
--------
* Supports .NET Framework 2.0/3.0/3.5/4.0/4.5 and up to 4.7.2
* Symbol renaming (Support WPF/BAML)
* Protection against **debuggers/profilers**
* Protection against **memory dumping**
* Protection against **tampering (method encryption)**
* **Control flow** obfuscation
* **Constant/resources** encryption
* **Reference hiding** proxies
* **Type scrambler** obfuscation (entry-point trampoline, fieldless types, BYREF/SZARRAY signatures)
* **One-way type erasure**: static classes merge into one synthetic root (fields/methods/nested compiler types, `typeof`/`ldtoken` rewiring, `.cctor` merge), while eligible reference classes become closed instantiations of a shared generic `Template<T0..Tn, TMarker>` (markers are `ArrayShape` lower-bound TypeSpecs), interface classes get interface-aware template closures with implicit/explicit dispatch, structs become closed `ValueTemplate<G0..Gn, TMarker>` value types, and nested types/containers are erased and reattached with rewritten signatures/MemberRefs/TypeSpecs/generic method handles
* **MethodImpl** interface dispatch weaving (generic instantiations, `jmp` slots, `modopt`/`modreq` proxy signatures)
* **Return-type overload**, **custom-modifier** and member-kind **collision** metadata
* **Custom-modifier overloads** (`modopt`/`modreq` field and method shadows, proxy call rewiring)
* **ECMA metadata traps** (warning-only duplicate `InterfaceImpl`/`MemberRef` rows, `MethodSemantics` `Other`/`Fire`, vararg `MemberRef` with `MethodDef` parent)
* **FieldRVA alias** ExplicitLayout overlapping capsules
* **Generic phantom** constrained proxies (recursive generic constraints, generalized `modopt`/`modreq` signatures)
* **Calli proxy** (`ldftn`/`ldvirtftn`/`calli` indirect calls with `FnPtrSig` locals)
* **TypedRef** constant transport (`mkrefany`/`refanytype`/`refanyval`)
* **EH region stitching** nested `try`/`filter`/`fault`/`finally`/`leave`
* **Multi-dimensional tables** rank-2 constants and typed non-zero lower-bound dispatch arrays
* **State capsules** (`initblk`/`stobj`/`cpblk`/`ldobj`/`sizeof` and truncation arithmetic)
* **de4dot metadata trap** (generic-interface MemberRefs with invisible Unicode names)
* Disable **decompilers**
* **Embedding dependency**
* **Compressing output**
* Extensible plugin API


Usage
-----
`Confuser.CLI <path to project file>`

The project file is a ConfuserEx Project (*.crproj).
The format of project file can be found in docs\ProjectFormat.md

You can also run the GUI application, `ConfuserEx.exe`

de4dot Benchmark Pipeline
-----
`tools/de4dot-pipeline.ps1` runs the UnitTest stress harness against a matrix of protection profiles and systematically measures de4dot resistance.

```powershell
# Full run (all profiles, 2 sequential de4dot passes + dnSpy Program decompilation)
pwsh -NoProfile -File tools/de4dot-pipeline.ps1

# Targeted profiles
pwsh -NoProfile -File tools/de4dot-pipeline.ps1 -Profiles rename,typescramble,full -Passes 2

# Parallel profiles
pwsh -NoProfile -File tools/de4dot-pipeline.ps1 -ThrottleLimit 4

# Rebuild the locally forked de4dot submodule before running
pwsh -NoProfile -File tools/de4dot-pipeline.ps1 -BuildDe4dot

# de4dot strategy matrix (default, --dont-rename, --keep-names, cflow options)
pwsh -NoProfile -File tools/run-de4dot-matrix.ps1 -Profiles rename,new_stack,full -ThrottleLimit 4
```

The pipeline:
* Builds `Confuser.CLI` and the forked `de4dot` submodule when needed.
* Generates one `.crproj` per profile in `tools/de4dot-profiles.psd1`.
* Runs the obfuscator, verifies UnitTest behavior/checksum, then runs de4dot detection and sequential `de4dot -f <input> -o <output>` passes.
* Executes every de4dot output to detect corrupted assemblies.
* Collects dnlib IL metrics, runtime overhead and decompiles the `Program` type through `dnSpy.Console.dll`.
* Reuses an obfuscation cache across de4dot strategies (`-ObfuscationCacheDir`, automatic in the matrix wrapper).
* Writes per-profile logs/results and aggregate `summary.json` / `summary.csv` under `UnitTest/bin/Release/de4dot-bench/`.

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
