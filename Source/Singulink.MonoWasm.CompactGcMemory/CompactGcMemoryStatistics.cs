using System.Globalization;

namespace Singulink.MonoWasm;

/// <summary>
/// The statistics of the package's allocator, read by <see cref="CompactGcMemory.GetStatistics"/>.
/// </summary>
/// <remarks>
/// The allocator serves the runtime's page-aligned requests of whole pages (the managed heap's 16 KB blocks and the pages of the GC's internal
/// allocator) from slabs; every other request of the runtime passes through to its own allocation. The values are counts since the app started,
/// except where they say otherwise.
/// </remarks>
public sealed class CompactGcMemoryStatistics
{
    internal CompactGcMemoryStatistics(uint[] values)
    {
        IsCheckedMode = values[1] != 0;
        PageSize = (int)values[2];
        SlabPages = (int)values[3];
        Slabs = (int)values[4];
        EmptySlabs = (int)values[5];
        PeakSlabs = (int)values[6];
        PagesInUse = values[7];
        PeakPagesInUse = values[8];
        ServedAllocations = values[9];
        ServedFrees = values[10];
        PassedAllocations = values[11];
        PassedFrees = values[12];
        SlabsAcquired = values[13];
        SlabsReleased = values[14];
        PagesZeroed = values[15];
        LengthMismatches = values[16];
        HeapEnd = values[17];
    }

    /// <summary>
    /// Gets a value indicating whether the allocator is the checked one (<c>MonoWasmCompactGcMemoryChecked</c>), which aborts the app on the first
    /// inconsistency.
    /// </summary>
    public bool IsCheckedMode { get; }

    /// <summary>
    /// Gets the size of a page in bytes: the runtime's page size on WebAssembly, which is also the size of the managed heap's blocks (16 KB).
    /// </summary>
    public int PageSize { get; }

    /// <summary>
    /// Gets the number of pages in a slab.
    /// </summary>
    public int SlabPages { get; }

    /// <summary>
    /// Gets the number of slabs the allocator holds now.
    /// </summary>
    public int Slabs { get; }

    /// <summary>
    /// Gets the number of the slabs held now that are entirely free (a few are kept before one goes back to the native allocator).
    /// </summary>
    public int EmptySlabs { get; }

    /// <summary>
    /// Gets the highest number of slabs held at once.
    /// </summary>
    public int PeakSlabs { get; }

    /// <summary>
    /// Gets the number of pages in use now.
    /// </summary>
    public uint PagesInUse { get; }

    /// <summary>
    /// Gets the highest number of pages in use at once.
    /// </summary>
    public uint PeakPagesInUse { get; }

    /// <summary>
    /// Gets the number of allocations the allocator served.
    /// </summary>
    public uint ServedAllocations { get; }

    /// <summary>
    /// Gets the number of its allocations that were freed.
    /// </summary>
    public uint ServedFrees { get; }

    /// <summary>
    /// Gets the number of the runtime's allocations that passed through to its own allocation (requests that aren't page-aligned whole pages).
    /// </summary>
    public uint PassedAllocations { get; }

    /// <summary>
    /// Gets the number of the runtime's frees that passed through to its own.
    /// </summary>
    public uint PassedFrees { get; }

    /// <summary>
    /// Gets the number of slabs taken from the native allocator.
    /// </summary>
    public uint SlabsAcquired { get; }

    /// <summary>
    /// Gets the number of slabs given back to the native allocator, which can then use that memory for anything.
    /// </summary>
    public uint SlabsReleased { get; }

    /// <summary>
    /// Gets the number of pages that were zeroed before they were handed out.
    /// </summary>
    public uint PagesZeroed { get; }

    /// <summary>
    /// Gets the number of frees whose length wasn't the length of the allocation (some of the runtime's frees pass a single page): the whole
    /// allocation is freed, as the runtime's own free does.
    /// </summary>
    public uint LengthMismatches { get; }

    /// <summary>
    /// Gets the end of the native heap (the C runtime's break), in bytes from the start of linear memory: the high-water mark of the memory that the
    /// app's native allocations, the managed heap's included, take.
    /// </summary>
    public uint HeapEnd { get; }

    /// <summary>
    /// Gets the bytes held in slabs, in use or not.
    /// </summary>
    public long SlabBytes => (long)Slabs * SlabPages * PageSize;

    /// <summary>
    /// Gets the bytes of the managed heap's pages that are in use.
    /// </summary>
    public long BytesInUse => (long)PagesInUse * PageSize;

    /// <summary>
    /// Gets the bytes free inside slabs that hold pages in use: memory that only the managed heap can use again until the slab is entirely free.
    /// </summary>
    public long HeldFreeBytes => SlabBytes - BytesInUse - ((long)EmptySlabs * SlabPages * PageSize);

    private const string Format =
        "{0:F1} MB in use in {1} slabs ({2:F1} MB free in slabs in use, {3} empty), peak {4:F1} MB; {5} allocations served, {6} passed through; " +
        "slabs acquired {7}, released {8}{9}";

    /// <inheritdoc/>
    public override string ToString() => string.Format(
        CultureInfo.InvariantCulture,
        Format,
        BytesInUse / 1048576.0,
        Slabs,
        HeldFreeBytes / 1048576.0,
        EmptySlabs,
        (long)PeakPagesInUse * PageSize / 1048576.0,
        ServedAllocations,
        PassedAllocations,
        SlabsAcquired,
        SlabsReleased,
        IsCheckedMode ? "; checked mode" : string.Empty);
}
