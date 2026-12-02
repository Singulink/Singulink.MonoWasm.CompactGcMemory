# Singulink.MonoWasm.CompactGcMemory

[![Chat on Discord](https://img.shields.io/discord/906246067773923490)](https://discord.gg/EkQhJFsBu6)
[![View nuget packages](https://img.shields.io/nuget/v/Singulink.MonoWasm.CompactGcMemory.svg)](https://www.nuget.org/packages/Singulink.MonoWasm.CompactGcMemory/)
[![Build and Test](https://github.com/Singulink/Singulink.MonoWasm.CompactGcMemory/workflows/build%20and%20test/badge.svg)](https://github.com/Singulink/Singulink.MonoWasm.CompactGcMemory/actions?query=workflow%3A%22build+and+test%22)

**Singulink.MonoWasm.CompactGcMemory** halves the memory that the managed heap of a .NET WebAssembly app on the Mono runtime takes. The managed heap is where the garbage collector keeps the app's .NET objects.

It applies to WebAssembly apps of .NET 10 and 11 on the Mono runtime, including Blazor and Uno Platform apps.

### About Singulink

We are a small team of engineers and designers dedicated to building beautiful, functional and well-engineered software solutions. We offer very competitive rates as well as fixed-price contracts and welcome inquiries to discuss any custom development / project support needs you may have.

This package is part of our **Singulink Libraries** collection. Visit https://github.com/Singulink to see our full list of publicly available libraries and other open-source projects.

## The Problem

A WebAssembly app has a single, contiguous memory, its linear memory. The C library (Emscripten's `malloc`) manages the part of it that native code uses, the native heap. On WebAssembly, the Mono runtime's garbage collector takes the managed heap from the native heap too.

The garbage collector asks the C library for each 16 KB block of the managed heap separately, aligned to 16 KB. The C library leaves a free gap of almost 16 KB in front of each block. So the managed heap takes about **twice its size** in the app's memory ([dotnet/runtime#136152](https://github.com/dotnet/runtime/issues/136152)).

That memory never shrinks, and it's limited to 2 GB. An app whose managed heap reaches about 850 MB can run out of memory and stop with "Garbage collector could not allocate 16384u bytes of memory for major heap section". Browsers discard large tabs well before 2 GB, especially on phones.

## What It Does

The package links a small page allocator into the app's native code, underneath the runtime's memory functions. It takes memory from the C library in slabs of 256 KB by default (see "Slab Size") and carves the heap's 16 KB blocks out of them. So each block takes its own size instead of about twice it.

Every other allocation of the runtime goes through as before. Slabs that empty go back to the C library for any other use.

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

The build output says whether the package applied:

- `Singulink.MonoWasm.CompactGcMemory: applied (...)` at normal verbosity;
- `Singulink.MonoWasm.CompactGcMemory: not applied: <reason>.` when it doesn't apply (see "When It Doesn't Apply").

### Requirements

- A WebAssembly app of the .NET WebAssembly SDK (`Microsoft.NET.Sdk.WebAssembly`, which Blazor and Uno Platform apps use too) on the Mono runtime of .NET 10 or 11.
- The .NET WebAssembly build tools: the `wasm-tools` workload (`wasm-tools-net10` for .NET 10 apps built with a .NET 11 SDK). The package compiles its allocator with the app's own Emscripten and links the app's native code again. Apps that are AOT-compiled, and most Uno Platform apps, do that anyway.

## Checking That It Works

`Singulink.MonoWasm.CompactGcMemory.IsActive` tells whether the allocator serves the running app's heap. `CompactGcMemory.GetStatistics()` returns its counters:

```csharp
using Singulink.MonoWasm;

Console.WriteLine(CompactGcMemory.IsActive);         // True
Console.WriteLine(CompactGcMemory.GetStatistics());  // 344.8 MB in use in 1380 slabs of 16 blocks (0.2 MB free in slabs in use, 0 empty), peak 344.8 MB; ...
```

To see the difference, compare the app's memory with and without the package (`MonoWasmCompactGcMemory=false`) at the same point of the app. Either:

- look at the browser's task manager, or
- in the app, compare `CompactGcMemoryStatistics.NativeHeapEnd` (the end of the native heap, which the managed heap's blocks are part of) with `GC.GetGCMemoryInfo().HeapSizeBytes`.

Without the package, the native heap grows by about twice the managed heap's blocks. With it, it grows by about their size.

## Results

The package saves the most when the managed heap is made of small objects, which all live in 16 KB blocks.

| Scenario | Managed heap at the peak | Native heap, without the package | Native heap, with it | Linear memory, without the package | Linear memory, with it |
|---|---|---|---|---|---|
| Small objects only (every byte in 16 KB blocks) | 344 MB | 710 MB | 388 MB | 783 MB | 412 MB |
| Mixed (37 MB in blocks, the rest in large objects, which never had the gap) | 305 MB | 367 MB | 333 MB | 412 MB | 344 MB |
| An app-like heap: a second peak after 1 object in 32 survived the first | 355 MB | 733 MB | 400 MB | 783 MB | 412 MB |

Method: the stress app of the package's repository (`Tests/Browser/StressApp`), run under Node, with the runtime packs 10.0.15 and 11.0.0, interpreted and AOT-compiled. Measured at the peak of each scenario: the end of the native heap (`sbrk`) and the app's linear memory, from the same build with and without the package. The numbers were the same within 2 MB for .NET 10 and 11, interpreted and AOT.

The repository's Blazor and Uno Platform apps ran in headless Chrome on .NET 10 and 11, interpreted and AOT-compiled. In each, the allocator served the heap (about 1,100 to 1,300 blocks for their 64 MB workloads), and every object the workloads checked was intact.

## What It Costs

- **Size:** `dotnet.native.wasm` grows by about 3 KB.
- **Build:** the app's native code is linked again in every configuration, Debug included. AOT-compiled apps and apps with other native code (such as Uno Platform's, with SkiaSharp) do it anyway.
- **Speed:** no slowdown was measured. With the default slab size, allocation-heavy code and full garbage collections were a few percent faster (up to 7%) on .NET 10 and 11, interpreted and AOT, and start-up showed no measurable difference. See "Timing" in [HOW-IT-WORKS.md](https://github.com/Singulink/Singulink.MonoWasm.CompactGcMemory/blob/main/HOW-IT-WORKS.md#timing).
- **Memory held after a peak:** memory the managed heap frees can stay reserved for the managed heap, where native code (SkiaSharp, for example) can't use it. This is the one cost that can matter, so it has its own section below.

### Memory Held After a Peak

The package takes memory from the C library in slabs of 16 blocks (256 KB) by default, and can give a slab back only when all 16 of its blocks are free. A single block that stays in use keeps its whole slab.

So when the managed heap shrinks after a peak, the blocks that survive keep their slabs. The free blocks in those slabs aren't lost: the managed heap uses them again when it grows. But native code can't use them until the slab empties.

**A typical case:** the app-like run from "Results". Its managed heap grows to 345 MB, then the app drops all but 1 object in 32.

| | Without the package | With it |
|---|---|---|
| Native heap at that peak | 711 MB | 389 MB |
| Free memory that native code can't use, after the peak | none | 33 MB |

**The worst case.** Exactly one block survives in every slab, so no slab empties and 15/16 of the peak stays reserved for the managed heap. A C test that allocates blocks the way the garbage collector does measured it: 256 MB of blocks, then native allocations of 4 KB each:

| Native code then allocates | Native heap without the package | With it |
|---|---|---|
| 128 MB (half the peak) | 511 MB | 383 MB |
| 256 MB (as much as the peak) | 511 MB | 511 MB |
| 384 MB (one and a half times the peak) | 511 MB | 639 MB |

The package can end up using more memory than no package in one situation only: after a large managed peak, native code allocates about as much memory as that peak or more, in pieces too large for the free memory left between the slabs still in use.

- **In the worst case,** once native code allocates about as much as the peak. At 1.5 times the peak (the last row), the package costs 128 MB more.
- **In the typical case,** in one of the twelve cases measured: native allocations of 1.5 times the peak, in 4 MB pieces. With the default slab size, the native heap ended 42 MB higher than without the package (10 MB higher in linear memory). In the other eleven cases (half to 1.5 times the peak, in pieces of 64 KB to 16 MB), the package used less (see "Slab Size").

**Does this concern your app?** Only if it builds up a large managed heap and afterwards allocates about as much native memory as that heap or more, such as many images or drawing surfaces. In every other case that was measured, the app uses less memory with the package, or the same.

**How to find out.** Measure the app both ways:

1. Build it once as usual, and once with the package turned off: `<MonoWasmCompactGcMemory>false</MonoWasmCompactGcMemory>` in the project file.
2. In each build, run the same heavy scenario to its end, and note the memory of the app's tab in the browser's task manager.
3. Keep the package if its build uses less memory, which is the usual result. If it uses more, your app allocates a lot of native memory after its managed peaks: try another slab size first (see "Slab Size"), and leave the package off only if no size uses less than the build without it.

How both cases above were measured is in [HOW-IT-WORKS.md](https://github.com/Singulink/Singulink.MonoWasm.CompactGcMemory/blob/main/HOW-IT-WORKS.md#fragmentation).

## Threads

With threads (`WasmEnableThreads`) on .NET 10, the package applies. It was tested with 6 threads allocating and checking object graphs at once in headless Chrome.

.NET 11 doesn't support threads on WebAssembly. So on .NET 11, the package doesn't apply to apps with threads, whatever `MonoWasmCompactGcMemory` is set to, and the build says so. In the package's tests on 11.0.0, threaded runs failed without the package too: `Task.Delay` and `System.Threading.Timer` never fired, and the stress runs hit a GC assertion or hung.

## Settings

| Property | Default | Meaning |
|---|---|---|
| `MonoWasmCompactGcMemory` | `true` | `false` turns the package off. |
| `MonoWasmCompactGcMemorySlabBlocks` | `16` | The blocks per slab: `4`, `8`, `16`, `32` or `64` (see "Slab Size"). The build fails on any other value. |
| `MonoWasmCompactGcMemoryChecked` | `false` | `true` links the checked allocator, which checks every page it hands out and stops the app on the first inconsistency, with a message. For an app's trial period, or to find out whether a problem comes from the package. |

## Slab Size

The package takes memory from the C library in slabs of 16 blocks by default; an app can set 4, 8, 32 or 64. Smaller slabs empty sooner after a peak, so they leave more of the memory the managed heap freed to native code. But smaller slabs make the peak itself a little larger (each slab loses up to 16 KB to alignment), and a large native allocation can't use small pieces of freed memory at all.

Measured for the app-like heap of the results above (a 345 MB peak, 1 object in 32 surviving): the native heap, and the app's linear memory in brackets, which is what the browser's task manager shows:

| After the peak, native code allocates | Without the package | 64 blocks | 32 | 16 | 8 | 4 |
|---|---|---|---|---|---|---|
| Nothing (the peak itself) | 711 MB (783) | 373 MB (412) | 378 MB (412) | 389 MB (412) | 411 MB (412) | 454 MB (495) |
| As much as the peak, in pieces of 64 KB | 712 MB (783) | 490 MB (495) | 445 MB (495) | 422 MB (495) | 411 MB (412) | 454 MB (495) |
| As much as the peak, in pieces of 4 MB | 712 MB (783) | 674 MB (690) | 639 MB (691) | 581 MB (593) | 499 MB (591) | 522 MB (594) |
| As much as the peak, in pieces of 16 MB | 1032 MB (1112) | 726 MB (806) | 731 MB (811) | 741 MB (805) | 763 MB (811) | 806 MB (806) |

Linear memory grows in steps of about a fifth of its size, so small differences in the native heap show there as a whole step, or not at all.

16 blocks is the default because every app pays the peak, on every peak, and 16 keeps it within 4% of the smallest (64 blocks) while holding a third as much as 64 after it. Smaller slabs were also slower in several builds: up to about 5% with 8 blocks and 7% with 4, in allocation and full collections (see "Timing" in [HOW-IT-WORKS.md](https://github.com/Singulink/Singulink.MonoWasm.CompactGcMemory/blob/main/HOW-IT-WORKS.md#timing)). What a smaller size gives back afterwards depends on what native code then allocates.

**8 blocks against 16.** At every peak, 8 costs about 22 MB more. At a slightly heavier peak than this one, that was a whole step of linear memory (495 MB against 412). After the peak, twelve cases were measured: native allocations of half, once and 1.5 times the peak, in pieces of 64 KB, 1 MB, 4 MB and 16 MB.

| Native heap with 8 blocks, compared with 16 | Cases |
|---|---|
| 82 MB lower | 2: once and 1.5 times the peak, in 4 MB pieces |
| 10 to 13 MB lower | 4 |
| 2 MB higher | 1: half the peak, in 4 MB pieces |
| About 22 MB higher | 5 |

On average over the twelve, 8 did better. All twelve are cases of heavy native use after a peak.

**16 blocks against the best size.** In ten of the twelve cases, 16 ended within 28 MB of the best size's native heap. In the two cases of the first row, it ended up to 83 MB higher.

Another size is worth trying if you know what your app allocates after its managed peaks:

- **8:** if, after its managed peaks, the app allocates about as much native memory as the peak or more, in pieces of a few MB or less.
- **32 or 64:** if it allocates little native memory afterwards, or allocates it in pieces of 16 MB or more (large images, drawing surfaces). Pieces that large don't fit in freed memory between slabs at any slab size, so the smaller peak of larger slabs is what counts.

To find out, measure the app as in "How to find out" above, with `<MonoWasmCompactGcMemorySlabBlocks>8</MonoWasmCompactGcMemorySlabBlocks>` (or another size) in the project file instead of turning the package off. The build output and `CompactGcMemory.GetStatistics()` say the slab size in use. Every measured case is in [HOW-IT-WORKS.md](https://github.com/Singulink/Singulink.MonoWasm.CompactGcMemory/blob/main/HOW-IT-WORKS.md#choosing-the-slab-size).

## When It Doesn't Apply

In a WebAssembly app where the package doesn't apply, the build says why, once, and the app builds and runs as without it. That happens when:

- `MonoWasmCompactGcMemory` is `false`;
- the app runs on CoreCLR (`UseMonoRuntime` is `false`);
- the runtime pack isn't 10.0.\* or 11.0.\*;
- the app uses threads on .NET 11, which doesn't support them on WebAssembly (see "Threads");
- the WebAssembly build tools aren't installed;
- `WasmBuildNative` is `false`;
- `WasmAllowUndefinedSymbols` is `true` (the link must be able to fail; see "Limits").

Projects that aren't WebAssembly apps (libraries, servers, other platforms of the same project) aren't affected, and the build says nothing.

From .NET 12, WebAssembly apps run on CoreCLR, and the package stops applying to them. It's a solution for .NET 10 and 11 apps on Mono.

## Runtime Versions

The package applies to every runtime pack 10.0.\* and 11.0.\*, including servicing releases that come out after it. It relies on internals of the Mono runtime, which were identical in every release from 10.0.0 to 10.0.15 and in 11.0.0.

A weekly check in the package's repository compares each new release with them ([MAINTAINING.md](https://github.com/Singulink/Singulink.MonoWasm.CompactGcMemory/blob/main/MAINTAINING.md#runtime-updates)). If one ever differs in a way that matters, a new version of the package will leave that release out, and its release notes will say so. Update the package when you update the runtime.

So an app can use a new release before that check has compared it. In that window, one thing protects the app: the build fails if a release stops defining one of the functions the package links under. A change in how the runtime uses those functions would not fail the build.

To apply the package only to runtime versions your app has tested, add a target like this one to the app's project file, with the versions you tested. Don't put it in `Directory.Build.targets`, which is imported too late.

```xml
<Target Name="KeepCompactGcMemoryToTestedRuntimes" AfterTargets="ResolveFrameworkReferences">
  <PropertyGroup Condition="'@(ResolvedRuntimePack->AnyHaveMetadataValue('NuGetPackageVersion', '10.0.15'))' != 'true'">
    <MonoWasmCompactGcMemory>false</MonoWasmCompactGcMemory>
  </PropertyGroup>
</Target>
```

With another runtime version, the build then says `not applied: MonoWasmCompactGcMemory is 'false'`.

## Limits

- Memory the managed heap frees can stay reserved for it: see "Memory Held After a Peak" above.
- Large objects (from about 8 KB) pass through unchanged. Those up to about 1 MB are aligned to 512 bytes, so their gap is under 512 bytes. Those above it are aligned to 16 KB, so their gap is under 16 KB, less than 2% of their size.
- The package relies on internals of the Mono runtime (see "Runtime Versions"). The link fails rather than build an app that runs without the allocator:
  - if a runtime stopped defining one of the functions the package links under, the app's build would fail with `undefined symbol: __real_mono_valloc` (or `__real_mono_valloc_aligned`, `__real_mono_vfree`);
  - the same error appears if a build step replaces `EmccExtraLDFlags` after the package added its flags;
  - another package that wraps the same functions fails the link with duplicate `__wrap_mono_valloc` symbols.
- The guards that stop the app on a bad free (an address the allocator didn't hand out, or a page freed twice) only see the slabs the allocator holds. A second free after its slab went back to the C library passes through to the runtime, as without the package.

## Removing It

Remove its `PackageReference`, or set `MonoWasmCompactGcMemory` to `false`. Nothing is left in the app; a clean removes the small file it generated in `obj`.
