# How Singulink.MonoWasm.CompactGcMemory Works

## The Problem in Detail

On WebAssembly, the Mono runtime gets the memory of its garbage-collected heap from `mono_valloc_aligned` (`src/mono/mono/utils/mono-mmap-wasm.c`), which is `posix_memalign` from Emscripten's C library. The GC asks for each 16 KB block of the heap on its own, aligned to 16 KB: on WebAssembly, `MS_BLOCK_ALLOC_NUM` is 1 (`sgen-marksweep.c`), because a block allocated in a batch couldn't be freed on its own.

Emscripten's allocator (dlmalloc) serves an aligned request by allocating its size plus the alignment and freeing the part in front of the aligned address. Consecutive blocks therefore alternate with free gaps of almost 16 KB, which only smaller allocations can use. A heap of 16 KB blocks takes about twice its size in linear memory, which never shrinks and is limited to 2 GB ([dotnet/runtime#136152](https://github.com/dotnet/runtime/issues/136152)).

## How It Works

The package links a page allocator, `native/singulink_compact_gc_memory.c`, into the app's native code, underneath the runtime's `mono_valloc`, `mono_valloc_aligned` and `mono_vfree`. The linker's `--wrap` option redirects every call of these functions to the package's `__wrap_` functions; Mono's own functions stay in the link as `__real_mono_valloc` and so on, and the allocator passes to them every request it doesn't serve.

- **What is served:** requests aligned to exactly one 16 KB page, for 1 to 16 whole pages. Everything else passes through unchanged (see "Who Calls It").
- **Slabs:** served pages come from slabs of 16 pages (256 KB), each one `posix_memalign` of the C library. A slab costs at most one alignment gap of under 16 KB, which dlmalloc keeps for smaller allocations: about 6% of the slab at most, instead of about 100% per block. Why 16 pages: see "Fragmentation".
- **Bitmaps:** each slab has a 64-bit bitmap (a slab can have up to 64 pages) of the pages in use, one of the first pages of allocations, one of the pages that may hold data, and one of the pages freed and not handed out since. The slabs are kept sorted by address; a free finds its slab by binary search.
- **Placement:** pages are taken from the lowest-addressed slab with room, which keeps the pages in use together and lets the slabs at higher addresses empty.
- **Giving memory back:** when a slab becomes entirely free, it goes back to the C library with `free` unless it is one of the 2 entirely free slabs that are kept. The C library then uses that memory for any allocation, native or managed.
- **Frees:** as the runtime's own `mono_vfree` (`g_free (addr)`) does, a free releases the whole allocation that starts at the address, whatever length it's given: the length is only used for the runtime's memory accounting.
- **Zeroing and accounting:** as the runtime's own functions do. Pages are zeroed unless the caller passes `MONO_MMAP_NOZERO`; in apps without threads, pages fresh from the C library's break (`sbrk`) are known to be zero and aren't zeroed again. Every allocation and free is accounted with `mono_account_mem`.
- **Threads:** a spin lock guards the slab table (see "Threads").
- **Checked mode:** `MonoWasmCompactGcMemoryChecked=true` links the same file compiled with `SINGULINK_CGM_CHECKED`, which adds guard checks (see "Checked Mode").

### Build Details

`buildTransitive/Singulink.MonoWasm.CompactGcMemory.targets` (imported for projects that reference the package directly or through others) runs `_MonoWasmCompactGcMemoryApply` after `ResolveFrameworkReferences`, in WebAssembly apps of the .NET WebAssembly SDK (`browser-wasm` and `UsingMicrosoftNETSdkWebAssembly` or `UsingMicrosoftNETSdkBlazorWebAssembly`). Unless one of the reasons in the README's "When It Doesn't Apply" holds, it adds the C file as a `NativeFileReference`, which the SDK compiles with the app's own Emscripten and which turns native relinking (`WasmBuildNative`) on, and appends the three `-Wl,--wrap=` flags to `EmccExtraLDFlags`. Each `__wrap_` function is exported (`EMSCRIPTEN_KEEPALIVE`), so it stays in the link even if nothing calls it: if a runtime stopped defining a wrapped function, its `__real_` symbol would be undefined and the link would fail, instead of linking without the allocator. That's why the package doesn't apply when `WasmAllowUndefinedSymbols` is `true`: the link would then succeed, and the app would abort on its first allocation that passes through. Two packages that wrap the same functions fail the link with duplicate `__wrap_` symbols, and a build step that replaces `EmccExtraLDFlags` after the package added its flags fails it with `undefined symbol: __real_mono_valloc`: both stop the build rather than run an app without its allocator.

NuGet imports the build file once per project, at the one version it resolved, however the package is referenced. If a project imports it again from another file (a hand-written `Import`, or a copy in another package), the first import sets the defaults and the paths of the allocator's files, the decision runs once, and warning `CGMEM001` names both files.

The assembly `Singulink.MonoWasm.CompactGcMemory.dll` (`netstandard2.0`) reads the allocator's statistics (`singulink_compact_gc_memory_stats`) through `DllImport`: the WebAssembly SDK names the native library of a `NativeFileReference` after its file, `singulink_compact_gc_memory`.

## Who Calls It

What the runtime asks the three functions for, by caller: recorded with a counting build in .NET 10 and 11 apps (`Tests/Browser`, interpreted, AOT and with threads), and read in the sources of each caller at `v10.0.15` and `v11.0.0`. The callers are the objects of the runtime packs that reference the functions (`llvm-nm`, recorded in `eng/runtime-sources.json`); the sources of each are in the weekly check. The diagnostics callers (EventPipe and the log profiler) were read, not run:

| Caller | Request | Served |
|---|---|---|
| The GC's major blocks (`sgen-marksweep.c`, `ms_get_empty_block`) | 16 KB aligned to 16 KB, one block per call; freed one block at a time (`major_free_swept_blocks`) | Yes |
| The GC's internal allocator (`lock-free-alloc.c`, `alloc_sb`) | 16 KB through `mono_valloc`, without zeroing (`MONO_MMAP_NOZERO`) | Yes |
| The interpreter's GC bitmap (`interp.c`, `get_context`) | 32 KB through `mono_valloc` | Yes |
| Lock-free arrays, memory managers (`lock-free-array-queue.c`, `memory-manager.c`) | One or more pages through `mono_valloc`; `memory-manager.c` frees chunks of several pages with one page's length. Not called in these apps | Yes |
| Large objects above about 1 MB (`sgen-los.c`) | Whole pages through `mono_valloc`, more than 16 pages | No: one gap of under 16 KB per object of over 1 MB |
| Large objects up to about 1 MB (`sgen-los.c`) | Aligned to 512 bytes, sizes that aren't whole pages; freed with another length | No: their gap is under 512 bytes |
| The nursery (`sgen-marksweep.c`) | 4 MB aligned to 4 MB | No |
| Card tables, hazard pointers, the interpreter's stack | Larger than 16 pages, or aligned to 16 bytes | No |
| EventPipe's GC heap dumps (`eventpipe/ep-rt-mono-profiler-provider.c`, `gc_heap_dump_mem_block_alloc`), linked with the diagnostics component | Blocks of 16 pages through `mono_valloc`, one page more per step for larger requests; each freed whole, with its own address and length (`gc_heap_dump_mem_block_free_all`). Not called in these apps | Blocks of 16 pages: yes, each in a slab of its own. Larger ones: no |
| The log profiler (`profiler/log.c`, `alloc_buffer`), with `WasmProfilers=log` | Buffers of at least 64 KB through `mono_valloc`; a larger buffer is freed with the default buffer's length (`free_buffer (buf, buf->size)`). Not called in these apps | Whole pages up to 16: yes, and the free releases the whole buffer, as `g_free` does. Other sizes: no |
| The code manager and Mono's private dlmalloc (`mono-codeman.c`, `utils/dlmalloc.c`) | Not called in these apps | Whatever they ask for, by the rule above |

## Invariants

What the allocator relies on, and where the runtime, the C library or the platform guarantees it. `MAINTAINING.md` says how each one is checked for new runtime releases.

1. **The page is 16 KB, and the GC's blocks are one page.** `mono_pagesize ()` returns 16384 on WebAssembly (`mono-mmap-wasm.c`), and `ms_block_size` is `mono_pagesize ()` (`sgen-marksweep.c`). The allocator serves alignments of exactly one page.
2. **`mono_valloc` is `mono_valloc_aligned` with the page alignment, and doesn't take an address hint.** `mono-mmap-wasm.c` asserts `addr == NULL` (`g_assert`, which stays on in release builds). The allocator passes any call with a hint through.
3. **A free releases the whole allocation at the address; the length is only accounting.** `mono_vfree` is `g_free (addr)` followed by `mono_account_mem (type, -length)` (`mono-mmap-wasm.c`). The allocator does the same: it frees the run of pages that the allocation at that address took, and accounts the length it's given.
4. **No caller frees part of an allocation, or an address it wasn't given.** With the runtime's own functions, either would pass to `free` a pointer that `malloc` never returned. In particular, the GC frees major blocks one at a time: `major_free_swept_blocks` only frees runs of neighbouring blocks when `MS_BLOCK_ALLOC_NUM` is more than 1, and it's 1 on WebAssembly (`sgen-marksweep.c`). The allocator stops the app with a message (`abort`) on a free of an address inside a slab that isn't the start of an allocation in use, rather than corrupt the heap.
5. **Pages must be zeroed unless `MONO_MMAP_NOZERO` is passed.** `mono_valloc_aligned` zeroes then (`mono-mmap-wasm.c`). Without threads, it skips memory above the break that the C library had before the call; the allocator does the same per slab. That memory was never used because Emscripten's dlmalloc never gives memory back to `sbrk` (`MORECORE_CANNOT_TRIM` and `HAVE_MMAP 0` in Emscripten's `system/lib/dlmalloc.c`, in 3.1.56 and 6.0.2), and WebAssembly's memory starts zeroed when it grows. With threads, another thread could allocate in between, so every page is zeroed, as the runtime does then. Checked mode verifies that every page that was never handed out before is zero when it's handed out without zeroing.
6. **`MONO_MMAP_NOZERO` is `1 << 10`, and `mono_account_mem` keeps the accounting.** `mono-mmap.h` and `mono-mmap.c`.
7. **The wrapped functions are defined in one object and called through relocations.** `mono_valloc`, `mono_valloc_aligned` and `mono_vfree` are defined only in `libmonosgen-2.0.a(mono-mmap-wasm.c.o)`, and the runtime packs are plain WebAssembly objects, not LTO bitcode, so `--wrap` reroutes every call, including `mono_valloc`'s call to `mono_valloc_aligned` in the same object, which wasm-ld also reroutes.
8. **Nothing the allocator calls while it holds its lock calls back into it.** Under its lock it only calls the C library's `posix_memalign`, `realloc` and `free`, which never call the runtime's functions (dlmalloc takes its own lock inside the allocator's, and never the other way round); `mono_account_mem` is called after the lock is released. Mono's private dlmalloc (`utils/dlmalloc.c`), which maps through `mono_valloc`, is a different allocator from the C library's.
9. **A thread can't be stopped while it holds the lock.** WebAssembly has no signals, and the multithreaded browser runtime suspends threads cooperatively (`MonoThreadSuspend` is `coop` with `WasmEnableThreads` in `src/mono/mono.proj`): a thread stops only at a safepoint of the runtime, and the allocator has none. The lock spins without `Atomics.wait`, so it is allowed on the browser's main thread; checked mode fails if a thread takes it twice.
10. **The allocator's code is compiled with atomics in apps with threads.** The SDK compiles the `NativeFileReference` with the app's threading flags (its link uses a shared memory, which the linker only allows when every object was compiled with atomics); the spin lock then uses `i32.atomic.rmw.xchg`.

## Fragmentation

A slab goes back to the C library only when all its pages are free: the GC's blocks don't move, and dlmalloc can't take back part of an allocation. After a peak, blocks that survive, scattered over the slabs, keep their slabs, and the free pages in those slabs are memory that only the managed heap (and the runtime's other served requests) can use again until the slab empties. Without the package, the freed blocks and their gaps go back to the C library for any use, so after a peak the package saves less than at it, and in one case can cost more (see "The bound" below).

The slab size decides it: a slab of `n` pages empties only if all `n` of its blocks died. Smaller slabs empty sooner, but cost more alignment gaps (one of under 16 KB per slab, which dlmalloc keeps for allocations that fit).

**Measured in the managed heap:** the stress app (`Tests/Browser/StressApp`, scenario `app 300`, .NET 11.0.0, interpreted, Node; `Tests/Browser/jobs/slabs.cmd` and `memory.cmd`). A managed peak of 340 MB of small objects, then all but 1 object in 32 dropped (15 MB survive, scattered), native allocations of half the peak, and a second peak:

| | End of the native heap at the first peak | Held free in slabs after the drop | Free in the C library after the drop |
|---|---|---|---|
| Without the package | 711 MB | none | 674 MB |
| Slabs of 64 pages (1 MB) | 373 MB | 100 MB in 117 slabs | 235 MB |
| Slabs of 32 pages | 378 MB | 57 MB in 146 slabs | 284 MB |
| **Slabs of 16 pages (the default)** | **389 MB** | **33 MB in 194 slabs** | **319 MB** |

In every case, the native allocations of half the peak fit in the C library's free memory, and the second peak, about 10 MB larger than the first, grew the native heap by about 11 MB with the package (21 MB without it).

**Measured in C, exactly:** `Tests/Singulink.MonoWasm.CompactGcMemory.NativeTests/Native/fragmentation.c` (the test `FragmentationBySlabSize` prints the numbers) allocates 256 MB of blocks as the GC does, with Mono's own allocation (`posix_memalign` each) and with the allocator. It then frees all but some of them, makes native allocations of a share of the peak (4 KB each), frees those, and fills the heap again. It measures the growth of the C library's break (`sbrk`), the high-water mark of the app's native memory, with Emscripten 3.1.56 and 6.0.2 (the same to the megabyte):

| Survivors of the peak, then native allocations | Mono's own | 64 pages | 32 pages | 16 pages |
|---|---|---|---|---|
| **Worst case:** one block per slab (1 in 16, evenly spread), then half the peak | 511 MB | 383 MB | 383 MB | 383 MB |
| The same, then the whole peak | 511 MB | 511 MB | 511 MB | 511 MB |
| The same, then one and a half times the peak | 511 MB | 639 MB | 639 MB | 639 MB |
| Every other block, then half the peak | 511 MB | 383 MB | 383 MB | 383 MB |
| **App-like:** 1 block in 16, scattered at random, then half the peak | 511 MB | 383 MB | 358 MB | 293 MB |

**The bound.** The worst survival pattern for the allocator is one block per slab: no slab empties, so after the peak about 15/16 of the peak's blocks stay held, and only the runtime's page allocations can use them. Native allocations made afterwards need memory of their own. Without the package, the same frees leave runs of 15 blocks and their gaps, about 480 KB each, which native allocations can use. So, for a peak of `P` MB of blocks followed by `N` MB of native allocations:

- with the package, the native heap ends near `1.06 P + N` (the blocks, the slabs' gaps, and the native allocations);
- without it, near `2 P`, and only grows past that when `N` exceeds the freed memory, about `1.9 P`.

The package costs more than Mono alone only when native code allocates more than the managed peak after it, and only with survivors spread over every slab. Then the difference is at most about what the slabs hold, 15/16 of `P`: 128 MB at one and a half times a 256 MB peak, as measured above. In every other case measured, it costs less, and the managed heap reuses what the slabs hold at its next peak. With threads, survivors scatter more: at the end of a 60-second .NET 10 run with 6 threads, 34 MB of blocks in use held 535 slabs with 99 MB free in them (`Tests/Browser/jobs/threads10.cmd`). Over 5 such runs each, the native heap still ended at 791 to 824 MB with the package, and 994 to 1,082 MB without it.

**The decision for 1.0:** slabs of 16 pages, the smallest size that still fits the largest request served (16 pages). They cost about 16 MB more at a 340 MB peak (5%), which stays free in the C library for allocations under 16 KB, and they hold back a third of what 64-page slabs do after a peak. No other mitigation is cheap: moving blocks is the GC's business, and dlmalloc can't take back the inside of an allocation. The slab size is a compile-time constant (`CGM_SLAB_PAGES`, 16 to 64): the stress tests also run with 32 and 64.

## Timing

Measured with `Tests/Browser/jobs/timing.cmd` on a shared 48-processor Windows build server, under Node. It runs the stress app's benchmarks with the same app built with and without the package, the two builds alternating, 7 rounds:

- `bench-alloc 30`: 1.1 GB of short-lived small objects, about 355 nursery collections;
- `bench-gc 20`: 20 full collections of a 170 MB heap;
- start-up: the time to create the runtime, over every run of each build (21).

The server couldn't be kept quiet: its CPU load was 34% when the run started and 3.5% when it ended. So each cell gives the median and, in brackets, the fastest and slowest run, in milliseconds (runtime packs 10.0.15 and 11.0.0):

| Build | Benchmark | Without the package | With it |
|---|---|---|---|
| .NET 10 interpreted | Allocation | 3205 (2735–4925) | 3874 (2509–5381) |
| .NET 10 interpreted | Full collections | 976 (679–1576) | 744 (673–1255) |
| .NET 10 interpreted | Start-up | 229 (192–805) | 252 (201–673) |
| .NET 11 interpreted | Allocation | 3573 (2751–6180) | 2778 (2274–5573) |
| .NET 11 interpreted | Full collections | 755 (683–1348) | 729 (663–994) |
| .NET 11 interpreted | Start-up | 209 (180–870) | 195 (169–952) |
| .NET 10 AOT | Allocation | 1570 (1403–1967) | 1512 (1291–1891) |
| .NET 10 AOT | Full collections | 735 (659–838) | 750 (658–905) |
| .NET 10 AOT | Start-up | 234 (204–641) | 225 (193–671) |
| .NET 11 AOT | Allocation | 1513 (1310–1625) | 1416 (1325–1651) |
| .NET 11 AOT | Full collections | 736 (677–854) | 790 (715–835) |
| .NET 11 AOT | Start-up | 226 (180–504) | 219 (193–245) |

In every row, the two ranges overlap, and the medians go both ways. Two earlier runs, with the same benchmarks, showed the same: one with slabs of 64 pages, and one with 16 pages while other jobs ran. **What that can and can't show:** the medians of the same build without the package moved between the runs by 10% to 44% interpreted, and by up to 10% AOT-compiled. So a difference smaller than about 20% interpreted, or 10% AOT-compiled, wouldn't have shown. No larger difference did. The allocator does less work per block than Mono's own path (a few bit operations under a lock, against `posix_memalign`, which splits a chunk for the alignment), and the same zeroing.

Checked mode wasn't timed: it fills every freed page and scans every page handed out again, so it's slower in allocation-heavy code.

## Threads

The GC allocates blocks from several threads at once (its list of empty blocks is lock-free, `ms_get_empty_block`), and sweeps free them from whichever thread runs the collection; the internal allocator is used from every thread. In the multithreaded apps of the browser runs, every call came from the runtime's worker threads, none from the browser's main thread.

With threads, the package applies on .NET 10 only: on .NET 11, the runtime's own threaded runs failed without the package (README, "Threads"), and the package doesn't apply there whatever the app sets.

One spin lock (`__atomic_exchange_n`) guards the slab table and its counters. The work under it is a few bit operations, and taking or giving back a slab (`posix_memalign` or `free`). Zeroing and checked mode's page checks happen outside the lock, on pages that already belong to the caller.

## Checked Mode

`MonoWasmCompactGcMemoryChecked=true` is meant for an app's soak period, or to find out whether a problem comes from the package. It costs a fill of every freed page and a scan of every page handed out again, so it's slower in allocation-heavy code. On top of the guards that are always on (a free of an address inside a slab that isn't the start of an allocation in use, such as an interior or misaligned address or a second free of pages while their slab is still held, stops the app), it:

- fills every freed page with a pattern and, when the page is handed out again, checks that the pattern is intact: a write to a GC page after it was freed stops the app;
- checks that a page handed out for the first time without zeroing is zero (invariant 5); a page handed out again without zeroing (`MONO_MMAP_NOZERO`) holds the pattern, which is checked instead;
- checks the whole slab table every 64 operations and when the statistics are read: sorted, non-overlapping, page-aligned slabs, allocations that start on pages in use, consistent counts;
- stops the app if the thread that holds the lock takes it again;
- prints one line when it starts serving, so that the app's output shows that checked mode is on.

The statistics say whether the checked allocator is linked (`CompactGcMemoryStatistics.IsCheckedMode`).

The guards only see the slabs the allocator holds. Once a slab has gone back to the C library, a second free of one of its pages passes through to the runtime's own free, exactly as it would without the package.

When a guard fires, the allocator writes `Singulink.MonoWasm.CompactGcMemory: <what> (address, length)` to the console's error output and stops the app with `abort`.

## Mono and CoreCLR

The package applies to the Mono runtime of .NET 10 and 11 apps. From .NET 12, WebAssembly apps run on CoreCLR, whose memory management is different: the package doesn't apply to CoreCLR apps (`UseMonoRuntime=false`) or to runtime packs other than 10.0.\* and 11.0.\*, and says so in the build output.
