using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Singulink.MonoWasm.CompactGcMemory.PackageTests.Infrastructure;

namespace Singulink.MonoWasm.CompactGcMemory.PackageTests;

/// <summary>
/// The statistics' layout: the values that the allocator's <c>singulink_compact_gc_memory_stats</c> writes (its <c>CGM_STAT_</c> constants) and the
/// properties of the packed assembly's <c>CompactGcMemoryStatistics</c> that read them.
/// </summary>
[TestClass]
public partial class StatisticsLayoutTests
{
    // Values that the properties compute from the others rather than read.
    private static readonly string[] DerivedProperties = ["SlabBytes", "BytesInUse", "PeakBytesInUse", "HeldFreeBytes"];

    private static Type StatisticsType => Assembly.LoadFrom(Path.Combine(TestEnvironment.ExtractedPackageDirectory, "lib", "netstandard2.0", TestEnvironment.PackageId + ".dll"))
        .GetType("Singulink.MonoWasm.CompactGcMemoryStatistics", throwOnError: true)!;

    [TestMethod]
    public void TheManagedIndexMatchesTheNativeConstants()
    {
        string source = File.ReadAllText(Path.Combine(TestEnvironment.ExtractedPackageDirectory, "native", "singulink_compact_gc_memory.c"));
        string[] native = NativeConstantRegex().Matches(source).Select(m => ToPascalCase(m.Groups[1].Value)).ToArray();
        string[] managed = Enum.GetNames(StatisticsType.GetNestedType("StatisticsIndex", BindingFlags.NonPublic)!);

        native.ShouldBe(managed);
    }

    [TestMethod]
    public void EachPropertyReadsItsValue()
    {
        var type = StatisticsType;
        var index = type.GetNestedType("StatisticsIndex", BindingFlags.NonPublic)!;
        int count = (int)Enum.Parse(index, "Count");
        long[] values = Enumerable.Range(0, count).Select(i => 1000L + i).ToArray();
        object statistics = type.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single().Invoke([values]);

        var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public);
        properties.Where(p => p.PropertyType != typeof(long) && p.Name != "IsCheckedMode").ShouldBeEmpty("Every value is a long.");

        foreach (var property in properties.Where(p => p.PropertyType == typeof(long) && !DerivedProperties.Contains(p.Name)))
        {
            Enum.IsDefined(index, property.Name).ShouldBeTrue($"{property.Name} has no position in the native layout.");
            property.GetValue(statistics).ShouldBe(values[(int)Enum.Parse(index, property.Name)], property.Name);
        }

        type.GetProperty("IsCheckedMode")!.GetValue(statistics).ShouldBe(true);
    }

    // CGM_STAT_PASSED_THROUGH_ALLOCATIONS -> PassedThroughAllocations
    private static string ToPascalCase(string name)
    {
        var builder = new StringBuilder();

        foreach (string word in name.Split('_'))
            builder.Append(word[0]).Append(word[1..].ToLowerInvariant());

        return builder.ToString();
    }

    [GeneratedRegex(@"^\s*CGM_STAT_([A-Z_]+)\s*[,}/]", RegexOptions.Multiline)]
    private static partial Regex NativeConstantRegex();
}
