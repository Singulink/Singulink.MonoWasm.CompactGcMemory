# How Singulink.MonoWasm.CompactGcMemory Works

## The Problem in Detail

On WebAssembly, the Mono runtime gets the memory of its garbage-collected heap from `mono_valloc_aligned` (`src/mono/mono/utils/mono-mmap-wasm.c`). That function is `posix_memalign` from Emscripten's C library.

The GC asks for each 16 KB block of the heap on its own, aligned to 16 KB. On WebAssembly, `MS_BLOCK_ALLOC_NUM` is 1 (`sgen-marksweep.c`), because a block allocated in a batch couldn't be freed on its own.

Emscripten's allocator (dlmalloc) serves an aligned request in two steps: it allocates the size plus the alignment, then frees the part in front of the aligned address. So consecutive blocks alternate with free gaps of almost 16 KB, which only smaller allocations can use. A heap of 16 KB blocks takes about twice its size in linear memory. Linear memory never shrinks and is limited to 2 GB ([dotnet/runtime#136152](https://github.com/dotnet/runtime/issues/136152)).

## How It Works

The package links a page allocator, `native/singulink_compact_gc_memory.c`, into the app's native code, underneath the runtime's `mono_valloc`, `mono_valloc_aligned` and `mono_vfree`:

- The linker's `--wrap` option redirects every call of these functions to the package's `__wrap_` functions.
- Mono's own functions stay in the link as `__real_mono_valloc` and so on.
- The allocator passes every request it doesn't serve to them.

A page here is 16 KB, the size of one GC block. The allocator works as follows:

- **What is served:** requests aligned to exactly one 16 KB page, for 1 to 16 whole pages, and no more pages than a slab has. Everything else passes through unchanged (see "Who Calls It").
- **Slabs:** served pages come from slabs of 16 pages (256 KB) by default, each one `posix_memalign` of the C library. An app can set 4, 8, 32 or 64 instead (`MonoWasmCompactGcMemorySlabBlocks`). A slab costs at most one alignment gap of under 16 KB, which dlmalloc keeps for smaller allocations. With 16 pages, that is about 6% of the slab at most, instead of about 100% per block. Why 16 pages, and when another size: see "Fragmentation".
- **Bitmaps:** each slab has four 64-bit bitmaps (a slab can have up to 64 pages):
  - the pages in use;
  - the first pages of allocations;
  - the pages that may hold data;
  - the pages freed and not handed out since.

  The slabs are kept sorted by address. A free finds its slab by binary search.
- **Placement:** pages are taken from the lowest-addressed slab with room. This keeps the pages in use together and lets the slabs at higher addresses empty.
- **Giving memory back:** when a slab becomes entirely free, it goes back to the C library with `free`, unless it is one of the 2 entirely free slabs that are kept. The C library then uses that memory for any allocation, native or managed.
- **Frees:** a free releases the whole allocation that starts at the address, whatever length it's given, as the runtime's own `mono_vfree` (`g_free (addr)`) does. The length is only used for the runtime's memory accounting.
- **Zeroing and accounting:** as the runtime's own functions do.
  - Pages are zeroed unless the caller passes `MONO_MMAP_NOZERO`.
  - In apps without threads, pages fresh from the C library's break (`sbrk`) are known to be zero and aren't zeroed again.
  - Every allocation and free is accounted with `mono_account_mem`.
- **Threads:** a spin lock guards the slab table (see "Threads").
- **Checked mode:** `MonoWasmCompactGcMemoryChecked=true` links the same file compiled with `SINGULINK_CGM_CHECKED`, which adds guard checks (see "Checked Mode").
- **Settings:** the slab size and checked mode are compile-time constants (`CGM_SLAB_PAGES`, `SINGULINK_CGM_CHECKED`), which the build sets (see "Build Details").

### Build Details

`buildTransitive/Singulink.MonoWasm.CompactGcMemory.targets` is imported for projects that reference the package directly or through others. It runs `_MonoWasmCompactGcMemoryApply` after `ResolveFrameworkReferences`, in WebAssembly apps of the .NET WebAssembly SDK (`browser-wasm` and `UsingMicrosoftNETSdkWebAssembly` or `UsingMicrosoftNETSdkBlazorWebAssembly`).

Unless one of the reasons in the README's "When It Doesn't Apply" holds, the target:

- writes a small C file into the app's intermediate folder (`obj/<configuration>/<framework>/singulink_compact_gc_memory/singulink_compact_gc_memory.c`): it defines the app's settings (`CGM_SLAB_PAGES` from `MonoWasmCompactGcMemorySlabBlocks`, and `SINGULINK_CGM_CHECKED` in checked mode) and includes the package's `native/singulink_compact_gc_memory.c`. The file is rewritten only when its content changes, so a changed setting is newer than the last link and the app's native code is linked again;
- adds that file as a `NativeFileReference`, which the SDK compiles with the app's own Emscripten, and which turns native relinking (`WasmBuildNative`) on. It has the package's file name, which names the native library that the package's assembly imports;
- appends the three `-Wl,--wrap=` flags to `EmccExtraLDFlags`.

Each `__wrap_` function is exported (`EMSCRIPTEN_KEEPALIVE`), so it stays in the link even if nothing calls it. If a runtime stopped defining a wrapped function, its `__real_` symbol would be undefined and the link would fail, instead of linking without the allocator. That's why the package doesn't apply when `WasmAllowUndefinedSymbols` is `true`: the link would then succeed, and the app would abort on its first allocation that passes through.

Two other cases also stop the build rather than run an app without its allocator:

- two packages that wrap the same functions fail the link with duplicate `__wrap_` symbols;
- a build step that replaces `EmccExtraLDFlags` after the package added its flags fails it with `undefined symbol: __real_mono_valloc`.

NuGet imports the build file once per project, at the one version it resolved, however the package is referenced. A project can still import it again from another file (a hand-written `Import`, or a copy in another package). Then the first import sets the defaults and the paths of the allocator's files, the decision runs once, and warning `CGMEM001` names both files.

The assembly `Singulink.MonoWasm.CompactGcMemory.dll` (`netstandard2.0`) reads the allocator's statistics (`singulink_compact_gc_memory_stats`) through `DllImport`. The library name it uses is `singulink_compact_gc_memory`, because the WebAssembly SDK names the native library of a `NativeFileReference` after its file.

## Who Calls It

The table lists what the runtime asks the three functions for, by caller. It comes from two sources:

- **Recorded:** a counting build in .NET 10 and 11 apps (`Tests/Browser`, interpreted, AOT and with threads).
- **Read:** the sources of each caller at `v10.0.15` and `v11.0.0`. The callers are the objects of the runtime packs that reference the functions (`llvm-nm`, recorded in `eng/runtime-sources.json`); the sources of each are in the weekly check.

The diagnostics callers (EventPipe and the log profiler) were read, not run.

| Caller | Request | Served |
|---|---|---|
| The GC's major blocks (`sgen-marksweep.c`, `ms_get_empty_block`) | 16 KB aligned to 16 KB, one block per call; freed one block at a time (`major_free_swept_blocks`) | Yes |
| The GC's internal allocator (`lock-free-alloc.c`, `alloc_sb`) | 16 KB through `mono_valloc`, without zeroing (`MONO_MMAP_NOZERO`) | Yes |
| The interpreter's GC bitmap (`interp.c`, `get_context`) | 32 KB (2 pages) through `mono_valloc` | Yes, with every slab size |
| Lock-free arrays, memory managers (`lock-free-array-queue.c`, `memory-manager.c`) | One or more pages through `mono_valloc`; `memory-manager.c` frees chunks of several pages with one page's length. Not called in these apps | Yes, up to the slab size; the free releases the whole chunk. Larger ones: no, and their free passes through |
| Large objects above about 1 MB (`sgen-los.c`) | Whole pages through `mono_valloc`, more than 16 pages | No: one gap of under 16 KB per object of over 1 MB |
| Large objects up to about 1 MB (`sgen-los.c`) | Aligned to 512 bytes, sizes that aren't whole pages; freed with another length | No: their gap is under 512 bytes |
| The nursery (`sgen-marksweep.c`) | 4 MB aligned to 4 MB | No |
| Card tables, hazard pointers, the interpreter's stack | Larger than 16 pages, or aligned to 16 bytes | No |
| EventPipe's GC heap dumps (`eventpipe/ep-rt-mono-profiler-provider.c`, `gc_heap_dump_mem_block_alloc`), linked with the diagnostics component | Blocks of 16 pages through `mono_valloc`, one page more per step for larger requests; each freed whole, with its own address and length (`gc_heap_dump_mem_block_free_all`). Not called in these apps | Blocks of 16 pages: yes with slabs of 16 pages or more, each in a slab of its own; no with slabs of 4 or 8. Larger ones: no |
| The log profiler (`profiler/log.c`, `alloc_buffer`), with `WasmProfilers=log` | Buffers of at least 64 KB through `mono_valloc`; a larger buffer is freed with the default buffer's length (`free_buffer (buf, buf->size)`). Not called in these apps | Whole pages up to 16 and up to the slab size: yes (the default buffer is 4 pages), and the free releases the whole buffer, as `g_free` does. Other sizes: no |
| The code manager and Mono's private dlmalloc (`mono-codeman.c`, `utils/dlmalloc.c`) | Not called in these apps | Whatever they ask for, by the rule above |

## Invariants

What the allocator relies on, and where the runtime, the C library or the platform guarantees it. `MAINTAINING.md` says how each one is checked for new runtime releases.

1. **The page is 16 KB, and the GC's blocks are one page.** `mono_pagesize ()` returns 16384 on WebAssembly (`mono-mmap-wasm.c`), and `ms_block_size` is `mono_pagesize ()` (`sgen-marksweep.c`). The allocator serves alignments of exactly one page.
2. **`mono_valloc` is `mono_valloc_aligned` with the page alignment, and doesn't take an address hint.** `mono-mmap-wasm.c` asserts `addr == NULL` (`g_assert`, which stays on in release builds). The allocator passes any call with a hint through.
3. **A free releases the whole allocation at the address; the length is only accounting.** `mono_vfree` is `g_free (addr)` followed by `mono_account_mem (type, -length)` (`mono-mmap-wasm.c`). The allocator does the same: it frees the run of pages that the allocation at that address took, and accounts the length it's given.
4. **No caller frees part of an allocation, or an address it wasn't given.** With the runtime's own functions, either would pass to `free` a pointer that `malloc` never returned.
   - In particular, the GC frees major blocks one at a time. `major_free_swept_blocks` only frees runs of neighbouring blocks when `MS_BLOCK_ALLOC_NUM` is more than 1, and it's 1 on WebAssembly (`sgen-marksweep.c`).
   - The allocator stops the app with a message (`abort`) on a free of an address inside a slab that isn't the start of an allocation in use, rather than corrupt the heap.
5. **Pages must be zeroed unless `MONO_MMAP_NOZERO` is passed.** `mono_valloc_aligned` zeroes them then (`mono-mmap-wasm.c`).
   - Without threads, it skips memory above the break that the C library had before the call; the allocator does the same per slab. That memory was never used, because Emscripten's dlmalloc never gives memory back to `sbrk` (`MORECORE_CANNOT_TRIM` and `HAVE_MMAP 0` in Emscripten's `system/lib/dlmalloc.c`, in 3.1.56 and 6.0.2). And WebAssembly's memory starts zeroed when it grows.
   - With threads, another thread could allocate in between, so every page is zeroed, as the runtime does then.
   - Checked mode verifies that every page that was never handed out before is zero when it's handed out without zeroing.
6. **`MONO_MMAP_NOZERO` is `1 << 10`, and `mono_account_mem` keeps the accounting.** `mono-mmap.h` and `mono-mmap.c`.
7. **The wrapped functions are defined in one object and called through relocations.** `mono_valloc`, `mono_valloc_aligned` and `mono_vfree` are defined only in `libmonosgen-2.0.a(mono-mmap-wasm.c.o)`. The runtime packs are plain WebAssembly objects, not LTO bitcode, so `--wrap` reroutes every call. That includes `mono_valloc`'s call to `mono_valloc_aligned` in the same object, which wasm-ld also reroutes.
8. **Nothing the allocator calls while it holds its lock calls back into it.**
   - Under its lock it only calls the C library's `posix_memalign`, `realloc` and `free`, which never call the runtime's functions. dlmalloc takes its own lock inside the allocator's, and never the other way round.
   - `mono_account_mem` is called after the lock is released.
   - Mono's private dlmalloc (`utils/dlmalloc.c`), which maps through `mono_valloc`, is a different allocator from the C library's.
9. **A thread can't be stopped while it holds the lock.** WebAssembly has no signals, and the multithreaded browser runtime suspends threads cooperatively (`MonoThreadSuspend` is `coop` with `WasmEnableThreads` in `src/mono/mono.proj`). A thread stops only at a safepoint of the runtime, and the allocator has none. The lock spins without `Atomics.wait`, so it is allowed on the browser's main thread. Checked mode fails if a thread takes it twice.
10. **The allocator's code is compiled with atomics in apps with threads.** The SDK compiles the `NativeFileReference` with the app's threading flags. (Its link uses a shared memory, which the linker only allows when every object was compiled with atomics.) The spin lock then uses `i32.atomic.rmw.xchg`.

## Fragmentation

A slab goes back to the C library only when all its pages are free. The GC's blocks don't move, and dlmalloc can't take back part of an allocation.

So after a peak, blocks that survive, scattered over the slabs, keep their slabs. Until a slab empties, its free pages can only be used again by the managed heap (and the runtime's other served requests). Without the package, the freed blocks and their gaps go back to the C library for any use. So after a peak the package saves less than at it, and it can cost more when native code then allocates about as much as the peak or more (see "The Bound" below).

The slab size decides how much is held. A slab of `n` pages empties only if all `n` of its blocks died. Smaller slabs empty sooner, but cost more alignment gaps: one of under 16 KB per slab, which dlmalloc keeps for allocations that fit. The default is 16 pages; an app can set 4, 8, 32 or 64 (`MonoWasmCompactGcMemorySlabBlocks`).

### Measured in the Managed Heap

What was done: the stress app built a managed heap of 345 MB of small objects, then dropped all but 1 object in 32 (15 MB survive, scattered). The heap is measured as in the README's results, with `GC.GetGCMemoryInfo().HeapSizeBytes`; `GC.GetTotalMemory` counts 340 MB of live objects at that peak. It then made native allocations of half the peak, and a second peak.

Smaller slabs hold less free memory after the drop and leave more of it to the C library, at the cost of a slightly larger native heap at the peak:

| Slab size | End of the native heap at the first peak | Held free in slabs after the drop | Free in the C library after the drop | Native heap growth at the second peak |
|---|---|---|---|---|
| Without the package | 711 MB | none | 674 MB | 21 MB |
| 64 pages (1 MB) | 373 MB | 100 MB in 117 slabs | 235 MB | 11 MB |
| 32 pages | 378 MB | 56 MB in 145 slabs | 284 MB | 11 MB |
| **16 pages (the default)** | **389 MB** | **33 MB in 195 slabs** | **319 MB** | **11 MB** |
| 8 pages | 411 MB | 19 MB in 277 slabs | 354 MB | 12 MB |
| 4 pages | 454 MB | 10 MB in 410 slabs | 406 MB | 13 MB |

Method: `Tests/Browser/StressApp`, scenario `app 300`, .NET 11.0.0, interpreted, under Node (`Tests/Browser/jobs/slabs.cmd` and `memory.cmd`).

After the drop:

- In every case, the native allocations of half the peak fit in the C library's free memory.
- The second peak was about 10 MB larger than the first: 355 MB against 345 MB. The last column is what it added to the native heap.

### Measured in C, Exactly

What was done: `Tests/Singulink.MonoWasm.CompactGcMemory.NativeTests/Native/fragmentation.c` allocates 256 MB of blocks as the GC does, in two ways: with Mono's own allocation (`posix_memalign` for each block) and with the allocator. It then:

1. frees all but some of the blocks;
2. makes native allocations of a share of the peak (4 KB each), and frees them;
3. fills the heap again.

What was measured: the growth of the C library's break (`sbrk`), which is the high-water mark of the app's native memory. Each row is a pattern of surviving blocks, followed by native allocations of the size given.

Every slab size does as well as or better than Mono's own allocation, except when one block survives in each slab and native code then allocates more than the peak:

| Survivors of the peak, then native allocations | Mono's own | 64-page slabs | 32-page slabs | 16-page slabs | 8-page slabs | 4-page slabs |
|---|---|---|---|---|---|---|
| **Worst case:** one block per slab, evenly spread (1 in 16 for Mono's own, 1 in `n` for slabs of `n` pages), then half the peak | 511 MB | 383 MB | 383 MB | 383 MB | 383 MB | 384 MB |
| The same, then the whole peak | 511 MB | 511 MB | 511 MB | 511 MB | 511 MB | 511 MB |
| The same, then one and a half times the peak | 511 MB | 639 MB | 639 MB | 639 MB | 639 MB | 639 MB |
| Every other block, then half the peak | 511 MB | 383 MB | 383 MB | 383 MB | 383 MB | 384 MB |
| **App-like:** 1 block in 16, scattered at random, then half the peak | 511 MB | 383 MB | 358 MB | 293 MB | 288 MB | 320 MB |
| The peak alone | 511 MB | 259 MB | 264 MB | 272 MB | 288 MB | 320 MB |

Method: the test `FragmentationBySlabSize` prints these numbers. It ran with Emscripten 3.1.56 and 6.0.2, and both gave the same numbers to the megabyte.

### The Bound

The worst survival pattern for the allocator is one block per slab. Then no slab empties, so after the peak about 15/16 of the peak's blocks stay held with slabs of 16 pages (`(n − 1)/n` with slabs of `n` pages), and only the runtime's page allocations can use them. Native allocations made afterwards need memory of their own.

Without the package, the same frees leave runs of 15 blocks and their gaps, about 480 KB each, which native allocations can use. So, for a peak of `P` MB of blocks followed by `N` MB of native allocations, the native heap ends:

- with the package, between `P + N` and `1.06 P + N` with slabs of 16 pages (`(1 + 1/n) P + N` with slabs of `n` pages): the blocks, the slabs' alignment gaps (`0.06 P`, each under 16 KB), and the native allocations. Native allocations that fit in the gaps fill them first, so with small ones it ends near `P + N`, as in the measurement above, whose allocations are 4 KB each;
- without it, near `2 P`. It only grows past that when `N` exceeds the freed memory, about `1.9 P`.

The package ends higher than Mono alone only when native code, after a peak, allocates more than the package leaves free plus what it saved at the peak, counting only the free memory that the native pieces fit in. How much native allocation that takes depends on how the survivors are spread and on the pieces' size:

- **One survivor in every slab** (the worst case): once native allocations exceed about the peak itself. At one and a half times a 256 MB peak, 128 MB more, as measured above; up to 15/16 of `P` with slabs of 16 pages.
- **The app-like run** (1 object in 32 surviving, 16-page slabs): with small native pieces that fit the freed memory, the same arithmetic puts this only beyond about 1.86 times the peak, by at most the 33 MB its slabs hold. Pieces too large for the runs between the held slabs move it closer: of twelve measured cases (half to one and a half times the peak, pieces of 64 KB to 16 MB), the package ended higher in one, one and a half times the peak in 4 MB pieces, by 42 MB (see "Choosing the Slab Size").

The managed heap reuses what the slabs hold at its next peak.

With threads, survivors scatter more. At the end of a 60-second .NET 10 run with 6 threads, 34 MB of blocks in use held 535 slabs, with 99 MB free in them (`Tests/Browser/jobs/threads10.cmd`). Over 5 such runs each, the native heap still ended at 791 to 824 MB with the package, and at 994 to 1,082 MB without it.

### Choosing the Slab Size

The default is 16 pages, the largest request served. An app can set 4, 8, 32 or 64 (`MonoWasmCompactGcMemorySlabBlocks`; the build fails on any other value). Those are the sizes measured here. Smaller slabs than 4 weren't measured: by the arithmetic of the gaps, 2 pages would pay up to 16 KB per 32 KB slab at every peak. A slab can't have more than 64 pages (one 64-bit bitmap).

What decides is what native code allocates after a managed peak: how much, and in what pieces. The free memory that the drop leaves in the C library lies in runs between the slabs that survivors keep, and a native allocation larger than those runs can't use them. So the stress app's app-like run (a 345 MB managed heap, 1 object in 32 surviving) was followed by native allocations of half, once and one and a half times the peak, in pieces of 64 KB, 1 MB, 4 MB and 16 MB, at every slab size and without the package. Each cell is the end of the native heap after those allocations, and the app's linear memory in brackets (MB):

| Native allocations after the drop | Without the package | 64 | 32 | 16 | 8 | 4 |
|---|---|---|---|---|---|---|
| None (the first peak) | 711 MB (783) | 373 MB (412) | 378 MB (412) | 389 MB (412) | 411 MB (412) | 454 MB (495) |
| half the peak, in pieces of 64 KB | 712 MB (783) | 374 MB (412) | 379 MB (412) | 389 MB (412) | 411 MB (412) | 454 MB (495) |
| as much as the peak, in pieces of 64 KB | 712 MB (783) | 490 MB (495) | 445 MB (495) | 422 MB (495) | 411 MB (412) | 454 MB (495) |
| one and a half times the peak, in pieces of 64 KB | 712 MB (783) | 662 MB (687) | 618 MB (687) | 594 MB (687) | 581 MB (591) | 576 MB (591) |
| half the peak, in pieces of 1 MB | 712 MB (783) | 374 MB (412) | 379 MB (412) | 389 MB (412) | 411 MB (412) | 454 MB (495) |
| as much as the peak, in pieces of 1 MB | 712 MB (783) | 491 MB (495) | 477 MB (495) | 469 MB (495) | 459 MB (495) | 454 MB (495) |
| one and a half times the peak, in pieces of 1 MB | 712 MB (783) | 664 MB (688) | 649 MB (688) | 641 MB (688) | 630 MB (688) | 614 MB (688) |
| half the peak, in pieces of 4 MB | 712 MB (783) | 502 MB (594) | 467 MB (495) | 409 MB (412) | 411 MB (412) | 454 MB (495) |
| as much as the peak, in pieces of 4 MB | 712 MB (783) | 674 MB (690) | 639 MB (691) | 581 MB (593) | 499 MB (591) | 522 MB (594) |
| one and a half times the peak, in pieces of 4 MB | 712 MB (783) | 850 MB (890) | 811 MB (891) | 753 MB (793) | 671 MB (691) | 694 MB (790) |
| half the peak, in pieces of 16 MB | 856 MB (888) | 550 MB (594) | 555 MB (594) | 565 MB (594) | 587 MB (594) | 630 MB (694) |
| as much as the peak, in pieces of 16 MB | 1032 MB (1112) | 726 MB (806) | 731 MB (811) | 741 MB (805) | 763 MB (811) | 806 MB (806) |
| one and a half times the peak, in pieces of 16 MB | 1208 MB (1224) | 902 MB (918) | 907 MB (923) | 917 MB (917) | 939 MB (1035) | 982 MB (1030) |

Method: `Tests/Browser/StressApp`, scenario `appnative 300 <KB> <%>`, .NET 11.0.0, interpreted, under Node (`Tests/Browser/jobs/native-pieces.cmd`). Linear memory, which is what a browser's task manager shows for the app, grows in steps of about a fifth of its size, so a small difference in the native heap can show there as a whole step, or not at all.

What the table shows:

- **Without the package, the native heap ended higher in every case but one:** one and a half times the peak in pieces of 4 MB, where 64, 32 and 16 pages ended 138, 99 and 42 MB higher than without the package (in linear memory 107, 108 and 10 MB), 4 pages 18 MB lower (7 MB higher in linear memory), and 8 pages 41 MB lower. Without the package, the freed blocks and their gaps lie in longer runs, which 4 MB pieces fit.
- **Native allocations of about the peak's size or more, in pieces up to 4 MB:** smaller slabs end lower, because the memory they leave fits those pieces: 8 or 4 pages ended lowest. At half the peak, pieces of 64 KB and 1 MB fit in what any slab size leaves, and 64 pages ended lowest. 4 MB pieces already didn't fit at 32 and 64 pages, and 16 pages ended lowest.
- **Pieces of 16 MB:** no free run left by the drop fits them, whatever the slab size, so the native heap ends at the peak plus the allocations, and larger slabs end lower: 64 pages best, 4 pages worst, by 80 MB.
- **Over the twelve cases,** the most each size ended above the best size was, in the native heap, 37 MB with 8 pages, 80 MB with 4, 82 MB with 16, 140 MB with 32 and 179 MB with 64. 8 pages also did best on average. In linear memory, it was 102 MB with 16, 113 MB with 4, 118 MB with 8, 199 MB with 64 and 200 MB with 32; that order turns on where linear memory's steps fall at this heap size (8's worst case is 21 MB of native heap that crossed a step), so it would change at another.

Every slab size below 64 also pays its alignment gaps at every peak: 16 MB more than 64-page slabs at this peak with 16 pages, 38 MB with 8 and 81 MB with 4. At a heavier peak that can be a step of linear memory: at the second peak of the `app` run ("Measured in the Managed Heap", 355 MB), the app's linear memory was 412 MB with 16, 32 or 64 pages and 495 MB with 8 or 4.

**The default stays 16 pages,** because every app pays the peak, on every peak: 16 pages keep it within 16 MB (4%) of the smallest (64 pages) and hold a third as much as 64 after it. 8 pages cost about 22 MB more at every peak, and what they give back afterwards depends on what native code then allocates: 10 to 13 MB in four of the twelve cases, 82 MB in the two with 4 MB pieces at once and 1.5 times the peak, and nothing in the other six, where they ended about 22 MB higher in five and 2 MB higher in one. 16 pages ended within 28 MB of the best size's native heap in all twelve cases except those two (83 MB). Another size is worth measuring only for an app whose native allocations after its managed peaks are known: about the peak's size or more, in pieces of a few MB or less, for 8; small, or in pieces of 16 MB and more, for 32 or 64. The README's "Slab Size" says how to measure it.

No other mitigation is cheap: moving blocks is the GC's business, and dlmalloc can't take back the inside of an allocation. The stress tests run with 4, 8, 16, 32 and 64 pages.

## Timing

With the default slab size, the package made allocation a few percent faster in every build, and full collections in three of the four; start-up showed no measurable difference. With slabs of 8 or 4 blocks, most of that gain wasn't measurable, and in several builds they were measurably slower than 16 blocks.

| Build | Benchmark | Without the package (median) | Slabs of 16 (the default) | Slabs of 8 | Slabs of 4 |
|---|---|---|---|---|---|
| .NET 10 interpreted | Allocation | 890 ms | 1.5% faster (0.7% to 3.1%) | 2.2% faster (1.8% to 3.6%) | no measurable difference |
| .NET 10 interpreted | Full collections | 587 ms | 5.1% faster (4.0% to 6.8%) | no measurable difference | no measurable difference |
| .NET 10 interpreted | Start-up | 67 ms | no measurable difference | no measurable difference | no measurable difference |
| .NET 11 interpreted | Allocation | 899 ms | 3.9% faster (1.4% to 4.8%) | no measurable difference | no measurable difference |
| .NET 11 interpreted | Full collections | 589 ms | 4.7% faster (1.4% to 7.0%) | no measurable difference | no measurable difference |
| .NET 11 interpreted | Start-up | 63 ms | no measurable difference | no measurable difference | no measurable difference |
| .NET 10 AOT | Allocation | 504 ms | 5.6% faster (2.7% to 7.1%) | 2.1% faster (0.3% to 5.5%) | no measurable difference |
| .NET 10 AOT | Full collections | 584 ms | 6.8% faster (3.6% to 9.8%) | no measurable difference | no measurable difference |
| .NET 10 AOT | Start-up | 70 ms | no measurable difference | no measurable difference | no measurable difference |
| .NET 11 AOT | Allocation | 509 ms | 5.0% faster (2.8% to 6.0%) | no measurable difference | no measurable difference |
| .NET 11 AOT | Full collections | 584 ms | no measurable difference | no measurable difference | no measurable difference |
| .NET 11 AOT | Start-up | 65 ms | no measurable difference | no measurable difference | no measurable difference |

| Build | Benchmark | Slabs of 8, against 16 | Slabs of 4, against 16 |
|---|---|---|---|
| .NET 10 interpreted | Allocation | no measurable difference | 1.4% slower (0.4% to 2.7%) |
| .NET 10 interpreted | Full collections | 3.6% slower (0.4% to 6.1%) | 5.6% slower (3.5% to 8.2%) |
| .NET 11 interpreted | Allocation | 2.5% slower (0.4% to 3.6%) | 2.5% slower (0.7% to 4.5%) |
| .NET 11 interpreted | Full collections | 4.6% slower (3.2% to 6.3%) | 6.2% slower (4.1% to 10.1%) |
| .NET 10 AOT | Allocation | no measurable difference | 4.2% slower (1.0% to 6.5%) |
| .NET 10 AOT | Full collections | no measurable difference | 7.0% slower (2.9% to 10.3%) |
| .NET 11 AOT | Allocation | 2.4% slower (1.2% to 4.8%) | 1.2% slower (0.4% to 4.6%) |
| .NET 11 AOT | Full collections | no measurable difference | no measurable difference |

Start-up showed no measurable difference between slab sizes either.

What a cell means: for each of 20 rounds, the build's time divided by the time of the other build in the same round (the build without the package in the first table, slabs of 16 in the second). A cell gives the median of those 20 ratios, and in brackets the range of the middle half of the rounds. Where that range includes no difference, the cell says "no measurable difference".

Method: `Tests/Browser/run-timing.ps1` ran the stress app's builds without the package and with slabs of 16, 8 and 4 blocks (.NET 10.0.15 and 11.0.0 runtime packs, interpreted and AOT-compiled) under Node 22.16.0 on an AMD Ryzen 7 9700X (8 cores, 16 logical processors), in 20 rounds of all 16 builds, in a rotating order. The benchmarks: `bench-alloc 30`, 1.1 GB of short-lived small objects (about 355 nursery collections); `bench-gc 20`, 20 full collections of a 170 MB heap; and start-up, the time to create the runtime, in each of the three runs per build and round.

The allocator does less work per block than Mono's own path, and the same zeroing. Its work is a few bit operations under a lock; Mono's is `posix_memalign`, which splits a chunk for the alignment. Smaller slabs have to be taken from the C library and given back more often: in the memory runs, slabs of 4 blocks did that about four times as often as slabs of 16.

Checked mode wasn't timed. It fills every freed page and scans every page handed out again, so it's slower in allocation-heavy code.

## Threads

The GC allocates blocks from several threads at once: its list of empty blocks is lock-free (`ms_get_empty_block`). Sweeps free blocks from whichever thread runs the collection, and the internal allocator is used from every thread. In the multithreaded apps of the browser runs, every call came from the runtime's worker threads, none from the browser's main thread.

With threads, the package applies on .NET 10 only. .NET 11 doesn't support threads on WebAssembly, so the package doesn't apply to threaded apps there, whatever the app sets (README, "Threads").

One spin lock (`__atomic_exchange_n`) guards the slab table and its counters. The work under it is a few bit operations, and taking or giving back a slab (`posix_memalign` or `free`). Zeroing and checked mode's page checks happen outside the lock, on pages that already belong to the caller.

## Checked Mode

`MonoWasmCompactGcMemoryChecked=true` is meant for an app's trial period, or to find out whether a problem comes from the package. It costs a fill of every freed page and a scan of every page handed out again, so it's slower in allocation-heavy code.

Some guards are always on, checked mode or not. A free of an address inside a slab that isn't the start of an allocation in use stops the app. That covers an interior or misaligned address, and a second free of pages while their slab is still held.

On top of those, checked mode:

- fills every freed page with a pattern and, when the page is handed out again, checks that the pattern is intact: a write to a GC page after it was freed stops the app;
- checks that a page handed out for the first time without zeroing is zero (invariant 5); a page handed out again without zeroing (`MONO_MMAP_NOZERO`) holds the pattern, which is checked instead;
- checks the whole slab table every 64 operations and when the statistics are read: sorted, non-overlapping, page-aligned slabs, allocations that start on pages in use, consistent counts;
- stops the app if the thread that holds the lock takes it again;
- prints one line when it starts serving, so that the app's output shows that checked mode is on.

The statistics say whether the checked allocator is linked (`CompactGcMemoryStatistics.IsCheckedMode`).

The guards only see the slabs the allocator holds. Once a slab has gone back to the C library, a second free of one of its pages passes through to the runtime's own free, exactly as it would without the package.

When a guard fires, the allocator writes `Singulink.MonoWasm.CompactGcMemory: <what> (address, length)` to the console's error output and stops the app with `abort`.

## Mono and CoreCLR

The package applies to the Mono runtime of .NET 10 and 11 apps. From .NET 12, WebAssembly apps run on CoreCLR, whose memory management is different. The package doesn't apply to CoreCLR apps (`UseMonoRuntime=false`) or to runtime packs other than 10.0.\* and 11.0.\*, and says so in the build output.
