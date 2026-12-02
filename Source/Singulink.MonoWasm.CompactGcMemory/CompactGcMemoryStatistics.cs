using System.Globalization;

namespace Singulink.MonoWasm;

/// <summary>
/// The statistics of the package's allocator, read by <see cref="CompactGcMemory.GetStatistics"/>.
/// </summary>
/// <remarks>
/// <para>
/// The allocator serves the runtime's requests for whole pages aligned to a page (the managed heap's 16 KB blocks, and the pages of the GC's internal
/// allocator) from slabs of several pages, which it takes from the app's native allocator (the C library's <c>malloc</c>). Every other request of the
/// runtime passes through to the runtime's own allocation, unchanged.
/// </para>
/// <para>
/// Counts are totals since the app started unless they say "now" or "peak". All values are 64-bit, so they don't wrap in a long-running app.
/// </para>
/// </remarks>
public sealed class CompactGcMemoryStatistics
{
    private const string Format =
        "{0:F1} MB in use in {1} slabs of {10} blocks ({2:F1} MB free in slabs in use, {3} empty), peak {4:F1} MB; {5} allocations served, " +
        "{6} passed through; slabs acquired {7}, released {8}{9}";

    internal CompactGcMemoryStatistics(long[] values)
    {
        IsCheckedMode = values[(int)StatisticsIndex.Checked] != 0;
        PageSize = values[(int)StatisticsIndex.PageSize];
        SlabPages = values[(int)StatisticsIndex.SlabPages];
        SlabCount = values[(int)StatisticsIndex.SlabCount];
        EmptySlabCount = values[(int)StatisticsIndex.EmptySlabCount];
        PeakSlabCount = values[(int)StatisticsIndex.PeakSlabCount];
        PagesInUse = values[(int)StatisticsIndex.PagesInUse];
        PeakPagesInUse = values[(int)StatisticsIndex.PeakPagesInUse];
        ServedAllocations = values[(int)StatisticsIndex.ServedAllocations];
        ServedFrees = values[(int)StatisticsIndex.ServedFrees];
        PassedThroughAllocations = values[(int)StatisticsIndex.PassedThroughAllocations];
        PassedThroughFrees = values[(int)StatisticsIndex.PassedThroughFrees];
        SlabsAcquired = values[(int)StatisticsIndex.SlabsAcquired];
        SlabsReleased = values[(int)StatisticsIndex.SlabsReleased];
        PagesZeroed = values[(int)StatisticsIndex.PagesZeroed];
        FreesWithOtherLength = values[(int)StatisticsIndex.FreesWithOtherLength];
        NativeHeapEnd = values[(int)StatisticsIndex.NativeHeapEnd];
    }

    /// <summary>
    /// The positions of the values that the allocator's <c>singulink_compact_gc_memory_stats</c> writes: the same order as its <c>CGM_STAT_</c>
    /// constants, which the package's tests compare with these names.
    /// </summary>
    internal enum StatisticsIndex
    {
        Magic,
        Checked,
        PageSize,
        SlabPages,
        SlabCount,
        EmptySlabCount,
        PeakSlabCount,
        PagesInUse,
        PeakPagesInUse,
        ServedAllocations,
        ServedFrees,
        PassedThroughAllocations,
        PassedThroughFrees,
        SlabsAcquired,
        SlabsReleased,
        PagesZeroed,
        FreesWithOtherLength,
        NativeHeapEnd,
        Count,
    }

    /// <summary>
    /// Gets a value indicating whether the linked allocator is the checked one (<c>MonoWasmCompactGcMemoryChecked</c>), which checks every page it
    /// hands out and aborts the app on the first inconsistency.
    /// </summary>
    public bool IsCheckedMode { get; }

    /// <summary>
    /// Gets the size of a page, in bytes: the runtime's page size on WebAssembly, which is also the size of the managed heap's blocks (16,384).
    /// </summary>
    public long PageSize { get; }

    /// <summary>
    /// Gets the number of pages (the managed heap's 16 KB blocks) in a slab: the app's <c>MonoWasmCompactGcMemorySlabBlocks</c>, 16 by default.
    /// </summary>
    public long SlabPages { get; }

    /// <summary>
    /// Gets the number of slabs that the allocator holds now, whether their pages are in use or not.
    /// </summary>
    public long SlabCount { get; }

    /// <summary>
    /// Gets the number of the slabs held now that have no page in use. A few are kept for the next allocations; beyond those, a slab that empties
    /// goes back to the native allocator.
    /// </summary>
    public long EmptySlabCount { get; }

    /// <summary>
    /// Gets the highest number of slabs held at once.
    /// </summary>
    public long PeakSlabCount { get; }

    /// <summary>
    /// Gets the number of pages handed out to the runtime and not freed yet.
    /// </summary>
    public long PagesInUse { get; }

    /// <summary>
    /// Gets the highest number of pages in use at once.
    /// </summary>
    public long PeakPagesInUse { get; }

    /// <summary>
    /// Gets the number of the runtime's allocations that the allocator served from its slabs. Each is one or more whole pages.
    /// </summary>
    public long ServedAllocations { get; }

    /// <summary>
    /// Gets the number of frees of allocations that the allocator served.
    /// </summary>
    public long ServedFrees { get; }

    /// <summary>
    /// Gets the number of the runtime's allocations that the allocator passed through to the runtime's own allocation, unchanged: requests that
    /// aren't whole pages aligned to a page, or are larger than the allocator serves (such as the nursery and large objects).
    /// </summary>
    public long PassedThroughAllocations { get; }

    /// <summary>
    /// Gets the number of the runtime's frees that the allocator passed through to the runtime's own free, because it didn't serve the allocation.
    /// </summary>
    public long PassedThroughFrees { get; }

    /// <summary>
    /// Gets the number of slabs taken from the native allocator.
    /// </summary>
    public long SlabsAcquired { get; }

    /// <summary>
    /// Gets the number of slabs given back to the native allocator, which can then use that memory for any allocation.
    /// </summary>
    public long SlabsReleased { get; }

    /// <summary>
    /// Gets the number of pages that the allocator zeroed before it handed them out. The runtime asks for zeroed pages except for its internal
    /// allocator's.
    /// </summary>
    public long PagesZeroed { get; }

    /// <summary>
    /// Gets the number of frees of a served allocation that gave another length than the allocation's. A diagnostic value: some of the runtime's
    /// frees give the length of one page for an allocation of several, and the allocator frees the whole allocation, as the runtime's own free does.
    /// </summary>
    public long FreesWithOtherLength { get; }

    /// <summary>
    /// Gets the end of the native heap now (the C library's break, <c>sbrk (0)</c>), as an offset in bytes from the start of the app's linear memory:
    /// the high-water mark of the memory that native allocations, the managed heap's included, have taken. It never goes down.
    /// </summary>
    public long NativeHeapEnd { get; }

    /// <summary>
    /// Gets the bytes held in slabs now, in use or not.
    /// </summary>
    public long SlabBytes => SlabCount * SlabPages * PageSize;

    /// <summary>
    /// Gets the bytes of the pages in use now.
    /// </summary>
    public long BytesInUse => PagesInUse * PageSize;

    /// <summary>
    /// Gets the highest number of bytes in use at once.
    /// </summary>
    public long PeakBytesInUse => PeakPagesInUse * PageSize;

    /// <summary>
    /// Gets the bytes free now inside slabs that have pages in use: memory that only the runtime's page allocations can use until the slab empties.
    /// </summary>
    public long HeldFreeBytes => SlabBytes - BytesInUse - (EmptySlabCount * SlabPages * PageSize);

    /// <summary>
    /// Returns a one-line summary of the statistics, in megabytes and counts.
    /// </summary>
    public override string ToString() => string.Format(
        CultureInfo.InvariantCulture,
        Format,
        BytesInUse / 1048576.0,
        SlabCount,
        HeldFreeBytes / 1048576.0,
        EmptySlabCount,
        PeakBytesInUse / 1048576.0,
        ServedAllocations,
        PassedThroughAllocations,
        SlabsAcquired,
        SlabsReleased,
        IsCheckedMode ? "; checked mode" : string.Empty,
        SlabPages);
}
