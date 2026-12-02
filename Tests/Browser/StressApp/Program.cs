using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Singulink.MonoWasm;

// Scenarios (the first argument), each printing "MEM", "BENCH" or "STRESS" lines that Tests/Browser/README.md explains:
//   hello                      start-up only
//   peak <MB>                  a mixed managed heap of <MB> (small objects, large ones below and above 1 MB), dropped, native allocations of half
//                              of it, and the same peak again
//   peaksmall <MB>             the same with small objects only: every byte in the managed heap's 16 KB blocks
//   app <MB>                   a peak of small objects where 1 object in 32, scattered, outlives it, then native allocations of half of it and a
//                              second peak: the fragmentation an app's long-lived objects cause
//   appnative <MB> <KB> <%>    the peak and drop of "app", then native allocations of <KB> each, up to <%> of the peak's managed heap
//   bench-alloc <rounds>       allocation-heavy timing: short-lived small objects, some surviving
//   bench-gc <rounds>          collection-heavy timing: full collections of a 150 MB heap of small objects
//   mtstress <seconds> <n>     n threads build and check object graphs at once
//   threads <n> <s> <work>     n threads run <work> for s seconds: none (sleep), spin, alloc (small allocations), print
static class Program
{
    private static readonly List<object> Live = [];
    private static int _failures;

    public static async Task<int> Main(string[] args)
    {
        string scenario = args.Length > 0 ? args[0] : "hello";
        int Arg(int index, int value) => args.Length > index ? int.Parse(args[index], CultureInfo.InvariantCulture) : value;

        Console.WriteLine($"APP START scenario={string.Join(' ', args)} active={CompactGcMemory.IsActive} main_thread={Environment.CurrentManagedThreadId}");
        Report("start");

        switch (scenario)
        {
            case "hello":
                break;
            case "peak":
                Peak(Arg(1, 300), smallOnly: false);
                break;
            case "peaksmall":
                Peak(Arg(1, 300), smallOnly: true);
                break;
            case "app":
                AppLike(Arg(1, 300));
                break;
            case "appnative":
                AppNative(Arg(1, 300), Arg(2, 64), Arg(3, 50));
                break;
            case "bench-alloc":
                BenchAlloc(Arg(1, 40));
                break;
            case "bench-gc":
                BenchGc(Arg(1, 20));
                break;
            case "mtstress":
                await MtStress(Arg(1, 60), Arg(2, 6));
                break;
            case "threads":
                await Threads(Arg(1, 2), Arg(2, 10), args.Length > 3 ? args[3] : "alloc");
                break;
            default:
                Console.WriteLine($"APP unknown scenario {scenario}");
                return 2;
        }

        Report("end");
        Console.WriteLine($"APP STATS {CompactGcMemory.GetStatistics()?.ToString() ?? "none"}");
        Console.WriteLine($"APP FAILURES {_failures}");
        return _failures == 0 ? 0 : 1;
    }

    // About 80% of the bytes in small objects (major heap blocks), 10% in 200 KB arrays (512-byte-aligned large objects) and 10% in 2 MB arrays
    // (page-aligned large objects), or only small objects.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Grow(int megabytes, bool smallOnly, string label, int keepOneIn = 0)
    {
        long target = (long)megabytes << 20, done = 0;
        var random = new Random(42);
        var kept = new List<object>();

        while (done < target)
        {
            int kind = smallOnly ? 0 : random.Next(10);

            if (kind < 8)
            {
                var chunk = new byte[256][];

                for (int i = 0; i < chunk.Length; i++)
                {
                    var array = new byte[16 + random.Next(200)];
                    Stamp(array);
                    chunk[i] = array;

                    if (keepOneIn > 0 && random.Next(keepOneIn) == 0)
                        kept.Add(array);
                }

                Live.Add(chunk);
                done += 256 * (16 + 100 + 16) + 1024 + 16;
            }
            else
            {
                var array = new byte[kind == 8 ? 200_000 : 2_000_000];
                Stamp(array);
                Live.Add(array);
                done += array.Length;
            }
        }

        Report(label);

        if (keepOneIn > 0)
        {
            Live.Clear();
            Live.Add(kept);
        }
    }

    private static void Stamp(byte[] array)
    {
        array[0] = (byte)array.Length;
        array[^1] = (byte)(array.Length >> 8);
    }

    private static void Verify(object item)
    {
        switch (item)
        {
            case byte[] array:
                if (array[0] != (byte)array.Length || array[^1] != (byte)(array.Length >> 8))
                    Interlocked.Increment(ref _failures);
                break;
            case byte[][] chunk:
                foreach (byte[] array in chunk)
                    Verify(array);
                break;
            case List<object> list:
                foreach (object entry in list)
                    Verify(entry);
                break;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Drop(string label, bool keep = false)
    {
        foreach (object item in Live)
            Verify(item);

        if (!keep)
            Live.Clear();

        ClearStack();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Report(label);
    }

    // Mono scans the WebAssembly stack conservatively: stale slots of earlier frames would keep dropped objects alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ClearStack()
    {
        Span<byte> region = stackalloc byte[256 * 1024];
        region.Clear();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void NativeHalf(int megabytes)
    {
        var natives = new List<IntPtr>();

        for (long total = 0; total < ((long)megabytes << 20) / 2; total += 65536)
            natives.Add(Marshal.AllocHGlobal(65536));

        Report("native-half");

        foreach (var pointer in natives)
            Marshal.FreeHGlobal(pointer);
    }

    private static void Peak(int megabytes, bool smallOnly)
    {
        Grow(megabytes, smallOnly, "peak1");
        Drop("dropped1");
        NativeHalf(megabytes);
        Grow(megabytes, smallOnly, "peak2");
        Drop("dropped2");
    }

    private static void AppLike(int megabytes)
    {
        Grow(megabytes, smallOnly: true, "peak1", keepOneIn: 32);
        Drop("dropped1", keep: true);
        NativeHalf(megabytes);
        Grow(megabytes, smallOnly: true, "peak2");
        Drop("dropped2", keep: true);
    }

    // After the app-like peak and drop, native allocations in pieces of one size (an image or a drawing surface is one large piece), up to a
    // share of the peak's managed heap: what the C library's free memory between the held slabs can serve depends on the pieces' size.
    private static void AppNative(int megabytes, int pieceKilobytes, int percent)
    {
        Grow(megabytes, smallOnly: true, "peak1", keepOneIn: 32);
        long peakHeap = GC.GetGCMemoryInfo().HeapSizeBytes;
        Drop("dropped1", keep: true);

        var natives = new List<IntPtr>();
        int piece = pieceKilobytes * 1024;

        for (long total = 0; total < peakHeap / 100 * percent; total += piece)
            natives.Add(Marshal.AllocHGlobal(piece));

        Report(string.Create(CultureInfo.InvariantCulture, $"native-{pieceKilobytes}k-{percent}pct"));

        foreach (var pointer in natives)
            Marshal.FreeHGlobal(pointer);
    }

    private static void BenchAlloc(int rounds)
    {
        var survivors = new object[200_000];
        var random = new Random(1);
        long allocated = 0;
        var stopwatch = Stopwatch.StartNew();

        for (int round = 0; round < rounds; round++)
        {
            for (int i = 0; i < 500_000; i++)
            {
                var array = new byte[16 + (i & 127)];
                allocated += array.Length;

                if ((i & 7) == 0)
                    survivors[random.Next(survivors.Length)] = array;
            }
        }

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"BENCH alloc ms={stopwatch.Elapsed.TotalMilliseconds:F0} allocated_mb={allocated >> 20} gen0={GC.CollectionCount(0)} gen1={GC.CollectionCount(1)} gen2={GC.CollectionCount(2)}"));
        GC.KeepAlive(survivors);
    }

    private static void BenchGc(int rounds)
    {
        Grow(150, smallOnly: true, "bench-heap");
        var stopwatch = Stopwatch.StartNew();

        for (int i = 0; i < rounds; i++)
            GC.Collect();

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"BENCH gc ms={stopwatch.Elapsed.TotalMilliseconds:F0} collections={rounds}"));
        Drop("bench-dropped");
    }

    // Each thread builds and drops object graphs: small objects, and large ones on both sides of 1 MB; every array is checked before the graph is
    // dropped. The main thread awaits the threads (without a timer, which never fires on .NET 11's multithreaded runtime: Tests/Browser/README.md),
    // so that the browser's thread stays free; the first thread reports every 10 seconds.
    private static async Task MtStress(int seconds, int threadCount)
    {
        var started = DateTime.UtcNow;
        var stop = started.AddSeconds(seconds);
        var nextReport = started.AddSeconds(10);
        long rounds = 0;
        int running = threadCount;
        var tasks = new List<Task>();

        for (int t = 0; t < threadCount; t++)
        {
            int seed = t;
            tasks.Add(Task.Factory.StartNew(() =>
            {
                var random = new Random(seed);

                while (DateTime.UtcNow < stop)
                {
                    var graph = new List<byte[]>();
                    long bytes = 0, target = (20L + random.Next(40)) << 20;

                    while (bytes < target)
                    {
                        int kind = random.Next(10_000);
                        int size = kind < 9_990 ? 16 + random.Next(300) : kind < 9_999 ? 100_000 + random.Next(500_000) : 1_100_000 + random.Next(2_000_000);
                        var array = new byte[size];
                        Stamp(array);
                        graph.Add(array);
                        bytes += size;
                    }

                    foreach (byte[] array in graph)
                        Verify(array);

                    Interlocked.Increment(ref rounds);

                    if (seed == 0 && DateTime.UtcNow >= nextReport)
                    {
                        Report($"mt+{(int)(DateTime.UtcNow - started).TotalSeconds}s rounds={Interlocked.Read(ref rounds)}");
                        nextReport = DateTime.UtcNow.AddSeconds(10);
                    }
                }

                // The last thread to finish reports: on .NET 11's multithreaded runtime, Main's continuation after awaiting the threads didn't
                // always run (Tests/Browser/README.md).
                if (Interlocked.Decrement(ref running) == 0)
                {
                    GC.Collect();
                    Report("mt-end");
                    Console.WriteLine($"STRESS rounds={Interlocked.Read(ref rounds)} threads={threadCount} seconds={seconds}");
                    Console.WriteLine($"APP STATS {CompactGcMemory.GetStatistics()?.ToString() ?? "none"}");
                    Console.WriteLine($"APP FAILURES {_failures}");
                    Console.WriteLine($"APP DONE {(_failures == 0 ? 0 : 1)}");
                }
            }, TaskCreationOptions.LongRunning));
        }

        await Task.WhenAll(tasks);
    }

    // The smallest reproduction of a hang: n threads doing <work> while the main thread awaits and reports every second.
    private static async Task Threads(int threadCount, int seconds, string work)
    {
        var stop = DateTime.UtcNow.AddSeconds(seconds);
        long[] progress = new long[threadCount];
        var tasks = new List<Task>();

        for (int t = 0; t < threadCount; t++)
        {
            int index = t;
            tasks.Add(Task.Factory.StartNew(() =>
            {
                Console.WriteLine($"THREAD {index} started on managed thread {Environment.CurrentManagedThreadId}");
                object? keep = null;

                while (DateTime.UtcNow < stop)
                {
                    switch (work)
                    {
                        case "none":
                            Thread.Sleep(10);
                            break;
                        case "spin":
                            Thread.SpinWait(1000);
                            break;
                        case "alloc":
                            for (int i = 0; i < 1000; i++)
                                keep = new byte[64];
                            break;
                        case "print":
                            Console.WriteLine($"THREAD {index} {progress[index]}");
                            Thread.Sleep(100);
                            break;
                    }

                    Interlocked.Increment(ref progress[index]);
                }

                GC.KeepAlive(keep);
                Console.WriteLine($"THREAD {index} done");
            }, TaskCreationOptions.LongRunning));
        }

        for (int tick = 1; !tasks.TrueForAll(t => t.IsCompleted); tick++)
        {
            await Task.Delay(1000);
            Console.WriteLine($"MAIN tick {tick} progress {string.Join(',', progress.Select(p => Interlocked.Read(ref p)))} gc0={GC.CollectionCount(0)}");
        }

        await Task.WhenAll(tasks);
        Console.WriteLine("THREADS done");
    }

    private static unsafe void Report(string label)
    {
        uint* malloc = stackalloc uint[3];
        Probe.probe_mallinfo(malloc);
        var statistics = CompactGcMemory.GetStatistics();
        string package = statistics == null ? "package=none" : string.Create(CultureInfo.InvariantCulture,
            $"slabs={statistics.SlabCount} in_use_mb={statistics.BytesInUse / 1048576.0:F1} held_free_mb={statistics.HeldFreeBytes / 1048576.0:F1} served={statistics.ServedAllocations} released={statistics.SlabsReleased}");

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"MEM {label} managed_mb={GC.GetTotalMemory(false) / 1048576.0:F1} heap_mb={GC.GetGCMemoryInfo().HeapSizeBytes / 1048576.0:F1} linear_mb={Probe.probe_heap_size() / 1048576.0:F1} sbrk_mb={Probe.probe_sbrk() / 1048576.0:F1} dl_free_mb={malloc[2] / 1048576.0:F1} {package}"));
    }
}

internal static unsafe class Probe
{
    [DllImport("probe")]
    public static extern uint probe_heap_size();

    [DllImport("probe")]
    public static extern uint probe_sbrk();

    [DllImport("probe")]
    public static extern void probe_mallinfo(uint* output);
}
