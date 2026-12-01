using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Singulink.MonoWasm;

/// <summary>
/// Tells whether the package's allocator is linked into the running app, and reads its statistics.
/// </summary>
/// <remarks>
/// The package's build files link the allocator into Mono WebAssembly apps of .NET 10 and 11 (see the package's README). In any other app, or when the
/// package didn't apply to the build, <see cref="IsActive"/> is <see langword="false"/> and <see cref="GetStatistics"/> returns <see
/// langword="null"/>.
/// </remarks>
public static class CompactGcMemory
{
    // The native library name is the allocator's file name (native\singulink_compact_gc_memory.c): the .NET WebAssembly SDK names the native
    // libraries of NativeFileReference items after their files.
    private const string LibraryName = "singulink_compact_gc_memory";

    private const long StatisticsMagic = 0x43474D32; // "CGM2", the allocator's CGM_STATS_MAGIC: the layout of CompactGcMemoryStatistics.StatisticsIndex

    /// <summary>
    /// Gets a value indicating whether the allocator is linked into the running app and serves the managed heap's memory.
    /// </summary>
    /// <remarks>
    /// It is <see langword="true"/> once the allocator has served a page, which the runtime asks for while it starts: the managed heap's first
    /// blocks. <see langword="false"/> means that the package didn't apply to the app's build (its build output says why), or that the runtime no
    /// longer calls the functions that the allocator is linked under, which the package's tests check for each runtime release.
    /// </remarks>
    public static bool IsActive => GetStatistics() is { ServedAllocations: > 0 };

    /// <summary>
    /// Gets the allocator's statistics, or <see langword="null"/> if it isn't linked into the running app.
    /// </summary>
    public static CompactGcMemoryStatistics? GetStatistics()
    {
        long[]? values = ReadStatistics();
        return values == null ? null : new CompactGcMemoryStatistics(values);
    }

    // A method of its own: catching the exception that a missing native library throws stays out of the callers' frames.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long[]? ReadStatistics()
    {
        if (!IsBrowser())
            return null;

        long[] values = new long[(int)CompactGcMemoryStatistics.StatisticsIndex.Count];

        try
        {
            int count = NativeMethods.singulink_compact_gc_memory_stats(values, values.Length);

            if (count < values.Length || values[(int)CompactGcMemoryStatistics.StatisticsIndex.Magic] != StatisticsMagic)
                return null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }

        return values;
    }

    private static bool IsBrowser() => RuntimeInformation.OSDescription == "Browser" || RuntimeInformation.IsOSPlatform(OSPlatform.Create("BROWSER"));

    private static class NativeMethods
    {
        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
#pragma warning disable SA1300, IDE1006 // The allocator's C name
        public static extern int singulink_compact_gc_memory_stats([Out] long[] values, int capacity);
#pragma warning restore SA1300, IDE1006
    }
}
