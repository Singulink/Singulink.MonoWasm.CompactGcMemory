# Maintaining Singulink.MonoWasm.CompactGcMemory

This file is for working on the package itself. For how the package works, see [HOW-IT-WORKS.md](HOW-IT-WORKS.md).

## Building and Testing

`dotnet test` in the repository's folder builds the package (`Source/Singulink.MonoWasm.CompactGcMemory/bin/<configuration>/`) and runs both test projects:

- `Singulink.MonoWasm.CompactGcMemory.NativeTests` compiles the allocator with each Emscripten that the .NET WebAssembly workloads of the `dotnet` on the `PATH` have installed (3.1.56 for .NET 10, 6.0.2 for .NET 11) and runs under Node:
  - the model-checked stress tests (`Native/stress.c`), single- and multithreaded, normal and checked, with several seeds;
  - the guard tests (`Native/guard.c`), which check that bad frees stop the app;
  - the measurement of the linear memory that blocks cost (`Native/fragmentation.c`), including the report by slab size.

  Without a WebAssembly workload, these tests are inconclusive.
- `Singulink.MonoWasm.CompactGcMemory.PackageTests` builds:
  - mock apps that import the package's build files from the extracted package (`TargetsTests`), as NuGet would;
  - real WebAssembly apps (`TestApp/`) that restore the package from a local feed and run under Node (`RealAppTests`). The real apps need Node, and the `wasm-tools` workload (and `wasm-tools-net10` with a .NET 11 SDK). Without them, those tests are inconclusive.

The repository builds with the .NET 10 SDK (`global.json`). The real apps build in folders outside it, with the newest SDK of the `dotnet` on the `PATH`.

The CI has two kinds of jobs:

- The `build-and-test` matrix (Windows, Linux, macOS) has no WebAssembly workload, so the native and real-app tests are skipped there. `eng/test-without-workload.ps1` runs the tests the same way on a machine that has the workloads, with a .NET 10 SDK of its own.
- The `webassembly` job installs the .NET 11 SDK, both workloads and Node 22, runs everything, and fails if any test was skipped. The one exception is the test of an app built without the WebAssembly build tools: the workloads installed there give every .NET 10 SDK those tools, so it can only run in the matrix (`eng/check-test-results.ps1 -AllowSkipped`).

`Tests/Browser` has the runs in headless Chrome that the tests don't cover:

- the stress app (memory, fragmentation, timing, threads), at every slab size;
- a Blazor app and an Uno Platform app;
- the minimal reproduction of the .NET 11 timer issue.

Its [README](Tests/Browser/README.md) says how to run them.

When you test a changed allocator in an app, bump the package's version or clean the app's `obj` folder: the build regenerates its small C file only when the file's content changes, and that content (the settings and the path of the package's `native/singulink_compact_gc_memory.c`) stays the same when the same version is repacked.

## Releasing

1. Change `Version` in `Source/Directory.Build.props`, and the versions in the `PackageReference` and `PackageVersion` examples of `README.md`.
2. `dotnet test -c Release` passes, with the WebAssembly workloads installed (the package tests build the packed package of that configuration).
3. `eng/check-runtime-sources.ps1` passes (see "Runtime Updates").
4. Commit and push.
5. Build the Release package as Singulink's NuGet publishing instructions say, and push `Source/Singulink.MonoWasm.CompactGcMemory/bin/Release/Singulink.MonoWasm.CompactGcMemory.<version>.symbols.nupkg` as is.

## Runtime Updates

The allocator relies on internals of the Mono runtime (HOW-IT-WORKS.md, "Invariants"):

- the wrapped functions and their behavior: `mono_valloc`, `mono_valloc_aligned` and `mono_vfree` in `mono-mmap-wasm.c`, `mono_account_mem` in `mono-mmap.c`, `MONO_MMAP_NOZERO` in `mono-mmap.h`;
- what their callers ask for and free (HOW-IT-WORKS.md, "Who Calls It").

It was checked against every release of the runtime packs from 10.0.0 to 10.0.15 and 11.0.0.

`eng/check-runtime-sources.ps1` checks each new release, and the `check runtime sources` workflow runs it every week. It looks at each released version of the runtime packs (`Microsoft.NETCore.App.Runtime.Mono.browser-wasm` for .NET 10 and 11, and its `multithread` variant for .NET 10 only: .NET 11 doesn't support threads on WebAssembly, so the package never applies to that pack) that isn't in `checkedVersions` of `eng/runtime-sources.json`. For each one, it compares two things with what's recorded there:

- **the sources:** for each file of `sources`, the whole file, the named C functions, or the lines with the named words, of dotnet/runtime at the release's tag;
- **the symbols:** the objects of the pack's static libraries that define or reference the wrapped functions (`llvm-nm`).

When it fails:

1. Look at what differs: a recorded function changed, or an object now references a wrapped function, or one of them moved.
2. Check the change against the invariants and the table "Who Calls It" of HOW-IT-WORKS.md. In particular:
   - Are all frees still of whole allocations?
   - Is a request now served that wasn't (page-aligned, whole pages, at most 16 and at most the slab size), and does it free what it allocated?
   - Do the wrapped functions still zero and account in the same way?
   - Did `MS_BLOCK_ALLOC_NUM`, `mono_pagesize ()` or the GC's block size change?
3. If the package still holds:
   - run the tests with the new runtime pack (the workloads of a new SDK);
   - record the release: `eng/check-runtime-sources.ps1 -Record` writes the new digests and symbols and adds the version to `checkedVersions`;
   - commit `eng/runtime-sources.json`.
4. If it doesn't:
   - change the allocator, or the list of runtime versions that `buildTransitive/Singulink.MonoWasm.CompactGcMemory.targets` applies to (`10.0.` and `11.0.`), and release a new version;
   - say it where users look, because apps on the previous version apply the package to that runtime release until they update: a GitHub release whose notes name the runtime release, and an issue pinned until the new version is out.

A new major version of the runtime (12.0 and later) isn't checked: the targets don't apply to it, and say so. From .NET 12, WebAssembly apps run on CoreCLR, which allocates its heap differently.

Emscripten matters too. The allocator relies on Emscripten's dlmalloc never giving memory back to `sbrk` (invariant 5). Each .NET major version brings its own Emscripten (3.1.56 for .NET 10, 6.0.2 for .NET 11). Check `system/lib/dlmalloc.c` of a new one for `MORECORE_CANNOT_TRIM` and `HAVE_MMAP 0`. The checked mode's zero check would also catch a change there.

## SDK Names

The package also relies on names of the .NET WebAssembly SDK (`WasmApp.Common.targets` and `BrowserWasmApp.targets`) that aren't all public. If an SDK renames one, the tests show it:

| Name | Use | If an SDK renames it |
|---|---|---|
| `ResolveFrameworkReferences`, `ResolvedRuntimePack` (`NuGetPackageId`, `NuGetPackageVersion`) | The decision runs after it, on the Mono runtime pack it resolved | The package doesn't apply: "the app has no Mono WebAssembly runtime pack" |
| `NativeFileReference` | Adds the C file to the native link; the SDK compiles `.c` files with the app's Emscripten | The allocator isn't linked: `CompactGcMemory.IsActive` is false |
| `EmccExtraLDFlags` | Adds the `--wrap` flags to the link | The allocator is linked but nothing calls it: `IsActive` is false |
| `WasmNativeWorkload` | Whether the WebAssembly build tools are installed | The package applies without them and the SDK fails the build, asking for the workload |
| `WasmBuildNative` | `false` means the app's native code isn't linked again | The same as `NativeFileReference` |
| `UsingMicrosoftNETSdkWebAssembly`, `UsingMicrosoftNETSdkBlazorWebAssembly` | Which projects are WebAssembly apps | The package doesn't apply, silently |
