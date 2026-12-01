using System.Runtime.InteropServices;
using Singulink.MonoWasm;

// Prints what the package tests check: whether the allocator is active, its statistics, and whether a GC workload whose objects are checked before
// they're dropped ran without a difference.
Console.WriteLine($"APP {Lib.Marker.Name}");
Console.WriteLine($"APP ACTIVE {CompactGcMemory.IsActive}");

long failures = 0;
var random = new Random(1);

for (int round = 0; round < 4; round++)
{
    var graph = new List<byte[]>();
    long bytes = 0;

    while (bytes < (48L << 20))
    {
        int kind = random.Next(1000);
        int size = kind < 995 ? 16 + random.Next(400) : kind < 999 ? 100_000 + random.Next(400_000) : 1_200_000 + random.Next(800_000);
        var array = new byte[size];
        array[0] = (byte)size;
        array[size - 1] = (byte)(size >> 8);
        array[size / 2] = (byte)(size >> 3);
        graph.Add(array);
        bytes += size;

        // A part of the graph survives into the next round, interleaved with what doesn't.
        if (random.Next(64) == 0)
            Survivors.List.Add(array);
    }

    foreach (byte[] array in graph)
    {
        if (array[0] != (byte)array.Length || array[^1] != (byte)(array.Length >> 8) || array[array.Length / 2] != (byte)(array.Length >> 3))
            failures++;
    }

    GC.Collect();
}

foreach (byte[] array in Survivors.List)
{
    if (array[0] != (byte)array.Length || array[^1] != (byte)(array.Length >> 8) || array[array.Length / 2] != (byte)(array.Length >> 3))
        failures++;
}

Console.WriteLine($"APP WORKLOAD {(failures == 0 ? "OK" : $"FAILED {failures}")}");
Console.WriteLine($"APP STATS {(CompactGcMemory.GetStatistics() is { } statistics ? statistics.ToString() : "none")}");
Console.WriteLine($"APP CHECKED {CompactGcMemory.GetStatistics()?.IsCheckedMode ?? false}");
Console.WriteLine($"APP SERVED {CompactGcMemory.GetStatistics()?.ServedAllocations ?? 0}");
Console.WriteLine($"APP OTHER {Other.Answer()}");
return failures == 0 ? 0 : 1;

internal static class Survivors
{
    public static readonly List<byte[]> List = [];
}

internal static class Other
{
    public static string Answer()
    {
        try
        {
            return other_native_answer().ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return "absent";
        }
    }

    [DllImport("other_native")]
    private static extern int other_native_answer();
}
