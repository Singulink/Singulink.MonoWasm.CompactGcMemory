# Singulink.MonoWasm.CompactGcMemory

[![Chat on Discord](https://img.shields.io/discord/906246067773923490)](https://discord.gg/EkQhJFsBu6)
[![View nuget packages](https://img.shields.io/nuget/v/Singulink.MonoWasm.CompactGcMemory.svg)](https://www.nuget.org/packages/Singulink.MonoWasm.CompactGcMemory/)
[![Build and Test](https://github.com/Singulink/Singulink.MonoWasm.CompactGcMemory/workflows/build%20and%20test/badge.svg)](https://github.com/Singulink/Singulink.MonoWasm.CompactGcMemory/actions?query=workflow%3A%22build+and+test%22)

**Singulink.MonoWasm.CompactGcMemory** halves the memory that the managed heap of a .NET WebAssembly app on the Mono runtime takes.

It applies to WebAssembly apps of .NET 10 and 11 on the Mono runtime, including Blazor and Uno Platform apps.

### About Singulink

We are a small team of engineers and designers dedicated to building beautiful, functional and well-engineered software solutions. We offer very competitive rates as well as fixed-price contracts and welcome inquiries to discuss any custom development / project support needs you may have.

This package is part of our **Singulink Libraries** collection. Visit https://github.com/Singulink to see our full list of publicly available libraries and other open-source projects.

## The Problem

On WebAssembly, the Mono runtime's garbage collector asks the C library for each 16 KB block of the managed heap separately, aligned to 16 KB. The C library leaves a free gap of almost 16 KB in front of each block, so the managed heap takes about **twice its size** in the app's memory ([dotnet/runtime#136152](https://github.com/dotnet/runtime/issues/136152)).

That memory never shrinks, and it's limited to 2 GB. An app whose managed heap reaches about 850 MB can run out of memory and stop with "Garbage collector could not allocate 16384u bytes of memory for major heap section", and browsers discard large tabs well before 2 GB, especially on phones.

## What It Does

The package links a small page allocator into the app's native code, underneath the runtime's memory functions. It carves the heap's 16 KB blocks out of slabs of 256 KB, so each block takes its own size instead of about twice it. Every other allocation of the runtime goes through as before, and slabs that empty go back to the C library for any other use.

How it works, and every assumption it makes about the runtime, is in [HOW-IT-WORKS.md](https://github.com/Singulink/Singulink.MonoWasm.CompactGcMemory/blob/main/HOW-IT-WORKS.md).

## Installation

Add the package to the WebAssembly app project, or to any project or package that the app references:

```xml
<PackageReference Include="Singulink.MonoWasm.CompactGcMemory" Version="1.0.0" />
```

With central package management, the `PackageReference` has no `Version`, and `Directory.Packages.props` has it:

```xml
<PackageVersion Include="Singulink.MonoWasm.CompactGcMemory" Version="1.0.0" />
```

The build output says whether it applied: `Singulink.MonoWasm.CompactGcMemory: applied (...)` at normal verbosity, or `Singulink.MonoWasm.CompactGcMemory: not applied: <reason>.` (see "When It Doesn't Apply").

### Requirements

- A WebAssembly app of the .NET WebAssembly SDK (`Microsoft.NET.Sdk.WebAssembly`, which Blazor and Uno Platform apps use too) on the Mono runtime of .NET 10 or 11.
- The .NET WebAssembly build tools: the `wasm-tools` workload (`wasm-tools-net10` for .NET 10 apps built with a .NET 11 SDK). The package compiles its allocator with the app's own Emscripten and links the app's native code again. Apps that are AOT-compiled, and most Uno Platform apps, do that anyway.

## Checking That It Works

`Singulink.MonoWasm.CompactGcMemory.IsActive` tells whether the allocator serves the running app's heap, and `CompactGcMemory.GetStatistics()` returns its counters:

```csharp
using Singulink.MonoWasm;

Console.WriteLine(CompactGcMemory.IsActive);         // True
Console.WriteLine(CompactGcMemory.GetStatistics());  // 344.8 MB in use in 1380 slabs (0.2 MB free in slabs in use, 0 empty), peak 344.8 MB; ...
```

To see the difference, compare the app's memory with and without the package (`MonoWasmCompactGcMemory=false`) at the same point of the app: in the browser's task manager, or in the app with `CompactGcMemoryStatistics.NativeHeapEnd` (the end of the native heap, which the managed heap's blocks are part of) against `GC.GetGCMemoryInfo().HeapSizeBytes`. Without the package, the native heap grows by about twice the managed heap's blocks; with it, by about their size.

## Results

Measured with the stress app of the package's repository (`Tests/Browser/StressApp`), run under Node, with the runtime packs 10.0.15 and 11.0.0, interpreted and AOT-compiled: the end of the native heap (`sbrk`) and the app's linear memory at the peak of each scenario, from the same build with and without the package. The numbers were the same within 2 MB for .NET 10 and 11, interpreted and AOT.

| Scenario | Managed heap at the peak | Without the package | With it |
|---|---|---|---|
| Small objects only (every byte in 16 KB blocks) | 344 MB | 710 MB (linear memory 783 MB) | 388 MB (412 MB) |
| Mixed (37 MB in blocks, the rest in large objects, which never had the gap) | 305 MB | 367 MB (412 MB) | 333 MB (344 MB) |
| An app-like heap: a second peak after 1 object in 32 survived the first | 355 MB | 733 MB (783 MB) | 400 MB (412 MB) |

In the Blazor and Uno Platform apps of the repository, run in headless Chrome on .NET 10 and 11, interpreted and AOT-compiled, the allocator served the heap (about 1,100 to 1,300 blocks for their 64 MB workloads) and every object the workloads checked was intact.

## What It Costs

- **Size:** `dotnet.native.wasm` grows by about 3 KB.
- **Build:** the app's native code is linked again in every configuration, Debug included; AOT-compiled apps and apps with other native code (such as Uno Platform's, with SkiaSharp) do it anyway.
- **Speed:** no difference showed in allocation-heavy and collection-heavy benchmarks and start-up, interpreted and AOT, on .NET 10 and 11. They ran on a shared build server, so a difference under about 20% (interpreted) or 10% (AOT) wouldn't have shown. See "Timing" in [HOW-IT-WORKS.md](https://github.com/Singulink/Singulink.MonoWasm.CompactGcMemory/blob/main/HOW-IT-WORKS.md#timing).
- **Memory held in slabs:** a slab of 16 blocks goes back to the C library only when all its blocks are free. Blocks that outlive a peak keep their slabs, and the free blocks in those slabs can only be used by the managed heap again, not by native code (SkiaSharp, for example). In the app-like heap above, 15 MB of surviving blocks held 33 MB free in their slabs; the gaps of Mono's own allocation cost ten times that at the peak.

  **The bound:** in the worst case, one block in each slab survives, and up to 15/16 of the peak's blocks stay held. The package then costs *more* memory than Mono alone if native code, after that peak, allocates more than the managed peak itself: by up to that held memory. Measured with 256 MB of blocks: the same 511 MB when native code then allocated 256 MB, and 639 MB against 511 MB when it allocated 384 MB. If your app allocates large native buffers (images, surfaces) after a large managed peak, compare its memory with `MonoWasmCompactGcMemory=false` at that point. Details in [HOW-IT-WORKS.md](https://github.com/Singulink/Singulink.MonoWasm.CompactGcMemory/blob/main/HOW-IT-WORKS.md#fragmentation).

## Threads

With threads (`WasmEnableThreads`) on .NET 10, the package applies, and was tested with 6 threads allocating and checking object graphs at once in headless Chrome.

On .NET 11, the package doesn't apply to apps with threads, whatever `MonoWasmCompactGcMemory` is set to, and the build says so. The runtime's own threaded runs failed in the package's tests without the package too: in .NET 11.0.0, `Task.Delay` and `System.Threading.Timer` never fire with threads, and the stress runs hit a GC assertion or hung. So no run could show that the package works there. The allocator is the same code, and its multithreaded tests pass with .NET 11's Emscripten.

A later version of the package can apply there once a .NET 11 runtime fires timers with threads and the package's threaded stress runs pass on it.

## Settings

| Property | Default | Meaning |
|---|---|---|
| `MonoWasmCompactGcMemory` | `true` | `false` turns the package off. |
| `MonoWasmCompactGcMemoryChecked` | `false` | `true` links the checked allocator, which checks every page it hands out and stops the app on the first inconsistency, with a message. For an app's trial period, or to find out whether a problem comes from the package. |

## When It Doesn't Apply

In a WebAssembly app where the package doesn't apply, the build says why, once, and the app builds and runs as without it:

- `MonoWasmCompactGcMemory` is `false`;
- the app runs on CoreCLR (`UseMonoRuntime` is `false`);
- the runtime pack isn't 10.0.\* or 11.0.\*;
- threads on .NET 11 (see "Threads");
- the WebAssembly build tools aren't installed;
- `WasmBuildNative` is `false`;
- `WasmAllowUndefinedSymbols` is `true` (the link must be able to fail; see "Limits").

Projects that aren't WebAssembly apps (libraries, servers, other platforms of the same project) aren't affected, and the build says nothing.

From .NET 12, WebAssembly apps run on CoreCLR, and the package stops applying to them. It's a solution for .NET 10 and 11 apps on Mono.

## Runtime Versions

The package applies to every runtime pack 10.0.\* and 11.0.\*, including servicing releases that come out after it. It relies on internals of the Mono runtime, which were identical in every release from 10.0.0 to 10.0.15 and in 11.0.0. A weekly check in the package's repository compares each new release with them ([MAINTAINING.md](https://github.com/Singulink/Singulink.MonoWasm.CompactGcMemory/blob/main/MAINTAINING.md#runtime-updates)); if one ever differs in a way that matters, a new version of the package will leave that release out, and its release notes will say so. Update the package when you update the runtime.

So an app can use a new release before that check has compared it. In that window, what protects the app is that the build fails if a release stops defining one of the functions the package links under. A change in how the runtime uses those functions would not fail the build.

To apply the package only to runtime versions your app has tested, add a target like this one to the app's project file (not `Directory.Build.targets`, which is imported too late), with the versions you tested:

```xml
<Target Name="KeepCompactGcMemoryToTestedRuntimes" AfterTargets="ResolveFrameworkReferences">
  <PropertyGroup Condition="'@(ResolvedRuntimePack->AnyHaveMetadataValue('NuGetPackageVersion', '10.0.15'))' != 'true'">
    <MonoWasmCompactGcMemory>false</MonoWasmCompactGcMemory>
  </PropertyGroup>
</Target>
```

With another runtime version, the build then says `not applied: MonoWasmCompactGcMemory is 'false'`.

## Limits

- The heap's blocks are packed only as tightly as the app's objects die: see "Memory held in slabs" above.
- Large objects (from about 8 KB) pass through unchanged. Those up to about 1 MB are aligned to 512 bytes, so their gap is under 512 bytes; those above it are aligned to 16 KB, so their gap is under 16 KB, less than 2% of their size.
- The package relies on internals of the Mono runtime (see "Runtime Versions"). If a runtime stopped defining one of the functions the package links under, the app's build would fail with `undefined symbol: __real_mono_valloc` (or `__real_mono_valloc_aligned`, `__real_mono_vfree`) rather than run without it. The same error appears if a build step replaces `EmccExtraLDFlags` after the package added its flags. Another package that wraps the same functions fails the link with duplicate `__wrap_mono_valloc` symbols.
- The guards that stop the app on a bad free (an address the allocator didn't hand out, or a page freed twice) only see the slabs the allocator holds; a second free after its slab went back to the C library passes through to the runtime, as without the package.

## Removing It

Remove its `PackageReference`, or set `MonoWasmCompactGcMemory` to `false`. Nothing is left in the app or its folders.
