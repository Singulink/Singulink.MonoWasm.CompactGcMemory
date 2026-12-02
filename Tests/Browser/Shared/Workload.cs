using System.Globalization;
using Singulink.MonoWasm;

// The workload of the real-app runs: object graphs whose arrays are checked before they're dropped, with survivors, then the package's statistics.
internal static class Workload
{
    public static void Run(string app)
    {
        Console.WriteLine($"APP {app} active={CompactGcMemory.IsActive}");
        long failures = 0;
        var random = new Random(1);
        var survivors = new List<byte[]>();

        for (int round = 0; round < 6; round++)
        {
            var graph = new List<byte[]>();
            long bytes = 0;

            while (bytes < (64L << 20))
            {
                int kind = random.Next(1000);
                int size = kind < 995 ? 16 + random.Next(400) : kind < 999 ? 100_000 + random.Next(400_000) : 1_200_000 + random.Next(800_000);
                var array = new byte[size];
                array[0] = (byte)size;
                array[size - 1] = (byte)(size >> 8);
                graph.Add(array);
                bytes += size;

                if (random.Next(64) == 0)
                    survivors.Add(array);
            }

            foreach (byte[] array in graph)
            {
                if (array[0] != (byte)array.Length || array[^1] != (byte)(array.Length >> 8))
                    failures++;
            }

            GC.Collect();
        }

        foreach (byte[] array in survivors)
        {
            if (array[0] != (byte)array.Length || array[^1] != (byte)(array.Length >> 8))
                failures++;
        }

        var statistics = CompactGcMemory.GetStatistics();
        Console.WriteLine($"APP {app} workload failures={failures}");
        Console.WriteLine($"APP {app} stats {statistics?.ToString() ?? "none"}");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"APP {app} heap_end_mb={(statistics?.NativeHeapEnd ?? 0) / 1048576.0:F1} served={statistics?.ServedAllocations ?? 0}"));
        Console.WriteLine($"APP DONE {(failures == 0 && statistics is { ServedAllocations: > 0 } ? 0 : 1)}");
    }
}
