using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Singulink.MonoWasm.CompactGcMemory.NativeTests.Infrastructure;

namespace Singulink.MonoWasm.CompactGcMemory.NativeTests;

/// <summary>
/// Runs the allocator against a model (Native/stress.c), checks that its guards stop the app on mistakes (Native/guard.c), and measures the linear
/// memory it saves (Native/fragmentation.c), with each installed Emscripten.
/// </summary>
[TestClass]
public partial class AllocatorTests
{
    public static IEnumerable<object[]> Versions => Emscripten.Versions;

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public void Stress(string version) => RunStress(version, threads: false, checkedMode: false, "400000", "1");

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public void StressChecked(string version) => RunStress(version, threads: false, checkedMode: true, "150000", "1");

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public void StressThreads(string version) => RunStress(version, threads: true, checkedMode: false, "300000", "6");

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public void StressThreadsChecked(string version) => RunStress(version, threads: true, checkedMode: true, "100000", "6");

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public void StressOtherSeeds(string version)
    {
        var emscripten = Emscripten.Get(version);
        string program = emscripten.Compile("stress.c", threads: false, checkedMode: true);

        foreach (string seed in new[] { "1", "99", "4242", "77777", "123456789" })
        {
            var (exitCode, output) = emscripten.RunProgram(program, "60000", "1", seed);
            exitCode.ShouldBe(0, output);
            output.ShouldContain("PASS");
        }
    }

    /// <summary>
    /// The slab size is a compile-time constant (16 pages by default, MonoWasmCompactGcMemorySlabBlocks): the allocator stays correct with the other
    /// sizes an app can set.
    /// </summary>
    [TestMethod]
    [DynamicData(nameof(Versions))]
    public void StressOtherSlabSizes(string version)
    {
        var emscripten = Emscripten.Get(version);

        foreach (string pages in new[] { "4", "8", "32", "64" })
        {
            var (exitCode, output) = emscripten.RunProgram(emscripten.Compile("stress.c", threads: false, checkedMode: true, $"-DCGM_SLAB_PAGES={pages}"), "100000", "1");
            exitCode.ShouldBe(0, $"{pages} pages:\n{output}");
            output.ShouldContain("PASS");
        }
    }

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public void CountsEachPassedThroughAllocationOnce(string version)
    {
        foreach (bool threads in new[] { false, true })
        {
            var emscripten = Emscripten.Get(version);
            var (exitCode, output) = emscripten.RunProgram(emscripten.Compile("counts.c", threads, checkedMode: false));
            exitCode.ShouldBe(0, output);
            output.ShouldContain("PASS");
        }
    }

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public void GuardsStopTheAppOnBadFrees(string version)
    {
        var emscripten = Emscripten.Get(version);

        foreach (bool checkedMode in new[] { false, true })
        {
            string program = emscripten.Compile("guard.c", threads: false, checkedMode);

            foreach (string scenario in new[] { "interior", "misaligned", "double" })
            {
                var (exitCode, output) = emscripten.RunProgram(program, scenario);
                exitCode.ShouldNotBe(0, $"{scenario}, checked {checkedMode}:\n{output}");
                output.ShouldContain("Singulink.MonoWasm.CompactGcMemory: mono_vfree of an address that this allocator didn't return", customMessage: output);
                output.ShouldNotContain("no guard fired");
            }
        }
    }

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public void CheckedModeStopsTheAppOnAWriteAfterFree(string version)
    {
        var emscripten = Emscripten.Get(version);

        var (exitCode, output) = emscripten.RunProgram(emscripten.Compile("guard.c", threads: false, checkedMode: true), "write-after-free");
        exitCode.ShouldNotBe(0, output);
        output.ShouldContain("checked mode: a freed GC page was written to after it was freed", customMessage: output);

        // Without checked mode, nothing notices: the guard costs a fill and a check of every freed page.
        (exitCode, output) = emscripten.RunProgram(emscripten.Compile("guard.c", threads: false, checkedMode: false), "write-after-free");
        exitCode.ShouldBe(0, output);
        output.ShouldContain("no guard fired");
    }

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public void BlocksCostTheirSize(string version)
    {
        var emscripten = Emscripten.Get(version);
        string program = emscripten.Compile("fragmentation.c", threads: false, checkedMode: false);

        var posix = Steps(emscripten.RunProgram(program, "posix", "oneperslab", "128"));
        var pages = Steps(emscripten.RunProgram(program, "pages", "oneperslab", "128"));

        // 128 MB of blocks: Mono's own allocation grows the heap by about twice that, the allocator's by about that, plus one alignment gap of
        // under 16 KB per slab of 16 pages (about 6%, which the C library keeps for smaller allocations).
        posix["peak1"].ShouldBeGreaterThan(240 * 1024);
        pages["peak1"].ShouldBeLessThan(140 * 1024);

        // A second peak reuses what the first left.
        posix["peak2"].ShouldBe(0);
        pages["peak2"].ShouldBe(0);
    }

    /// <summary>
    /// Reports (in the test's output) the linear memory growth of each step of the fragmentation scenarios, for Mono's own allocation and for the
    /// allocator with slabs of 4, 8, 16, 32 and 64 pages: the measurements of the slab size that HOW-IT-WORKS.md, "Fragmentation", gives.
    /// </summary>
    [TestMethod]
    [DynamicData(nameof(Versions))]
    public void FragmentationBySlabSize(string version)
    {
        var emscripten = Emscripten.Get(version);
        var programs = new Dictionary<string, string>
        {
            ["posix"] = emscripten.Compile("fragmentation.c", threads: false, checkedMode: false),
            ["pages4"] = emscripten.Compile("fragmentation.c", threads: false, checkedMode: false, "-DCGM_SLAB_PAGES=4"),
            ["pages8"] = emscripten.Compile("fragmentation.c", threads: false, checkedMode: false, "-DCGM_SLAB_PAGES=8"),
            ["pages16"] = emscripten.Compile("fragmentation.c", threads: false, checkedMode: false, "-DCGM_SLAB_PAGES=16"),
            ["pages32"] = emscripten.Compile("fragmentation.c", threads: false, checkedMode: false, "-DCGM_SLAB_PAGES=32"),
            ["pages64"] = emscripten.Compile("fragmentation.c", threads: false, checkedMode: false, "-DCGM_SLAB_PAGES=64"),
        };

        // Native allocations of half the peak after it, and for the worst case also of the whole peak and one and a half times it: past the peak, the package costs more.
        foreach (var (scenario, native) in new[] { ("oneperslab", "50"), ("oneperslab", "100"), ("oneperslab", "150"), ("everyother", "50"), ("app", "50") })
        {
            long posixPeak = 0;

            foreach (var (name, program) in programs)
            {
                var steps = Steps(emscripten.RunProgram(program, name == "posix" ? "posix" : "pages", scenario, "256", native));
                System.Console.WriteLine($"FRAGMENTATION {version} {scenario} native {native}% {name}: " +
                    string.Join(", ", steps.Select(s => $"{s.Key} +{s.Value / 1024} MB")) + $", total {steps.Values.Sum() / 1024} MB");

                // Whatever the slab size, a peak of blocks costs its blocks and at most one alignment gap of 16 KB per slab (a quarter more with
                // slabs of 4 pages), which is well under Mono's own, and a second peak next to nothing (80 KB with 4-page slabs).
                if (name == "posix")
                {
                    posixPeak = steps["peak1"];
                }
                else
                {
                    int pages = int.Parse(name["pages".Length..], System.Globalization.CultureInfo.InvariantCulture);
                    steps["peak1"].ShouldBeLessThanOrEqualTo((256 * 1024) + (256 * 1024 / pages) + 1024);
                    steps["peak1"].ShouldBeLessThan(posixPeak * 7 / 10);
                    steps["peak2"].ShouldBeLessThanOrEqualTo(1024);
                }
            }
        }
    }

    private static void RunStress(string version, bool threads, bool checkedMode, string iterations, string threadCount)
    {
        var emscripten = Emscripten.Get(version);
        string program = emscripten.Compile("stress.c", threads, checkedMode);
        var (exitCode, output) = emscripten.RunProgram(program, iterations, threadCount);
        System.Console.WriteLine($"STRESS {version} threads={threads} checked={checkedMode}: {output.Trim()}");
        exitCode.ShouldBe(0, output);
        output.ShouldContain("PASS");
        output.ShouldContain($"checked {(checkedMode ? 1 : 0)}");
    }

    private static Dictionary<string, long> Steps((int ExitCode, string Output) run)
    {
        run.ExitCode.ShouldBe(0, run.Output);
        return StepRegex().Matches(run.Output).ToDictionary(m => m.Groups[1].Value, m => long.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture));
    }

    [GeneratedRegex(@"^STEP (\S+) (\d+)", RegexOptions.Multiline)]
    private static partial Regex StepRegex();
}
