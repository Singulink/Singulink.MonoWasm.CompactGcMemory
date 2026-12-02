using System.IO;
using System.Linq;
using Singulink.MonoWasm.CompactGcMemory.PackageTests.Infrastructure;

namespace Singulink.MonoWasm.CompactGcMemory.PackageTests;

/// <summary>
/// The package's decision, with mock apps: when it adds the allocator to the native link, and what it says when it doesn't.
/// </summary>
[TestClass]
public class TargetsTests
{
    private const string Wraps = "-Wl,--wrap=mono_valloc -Wl,--wrap=mono_valloc_aligned -Wl,--wrap=mono_vfree";

    private static string NormalSource => Path.Combine(TestEnvironment.ExtractedPackageDirectory, "native", "singulink_compact_gc_memory.c");

    [TestMethod]
    [DataRow("Microsoft.NETCore.App.Runtime.Mono.browser-wasm", "10.0.0")]
    [DataRow("Microsoft.NETCore.App.Runtime.Mono.browser-wasm", "10.0.15")]
    [DataRow("Microsoft.NETCore.App.Runtime.Mono.multithread.browser-wasm", "10.0.15")]
    [DataRow("Microsoft.NETCore.App.Runtime.Mono.browser-wasm", "11.0.0")]
    [DataRow("Microsoft.NETCore.App.Runtime.Mono.browser-wasm", "11.0.3")]
    public void AppliesToMonoAppsOfCheckedRuntimes(string runtimePack, string version)
    {
        using var app = new MockApp("applies");
        var result = app.Build($"MockRuntimePackId={runtimePack}", $"MockRuntimePackVersion={version}").ShouldSucceed();

        AssertAllocator(app);
        app.LinkFlags.ShouldBe(Wraps);
        result.NotAppliedLines.ShouldBeEmpty();
        result.AppliedLines.ShouldBe([$"{TestEnvironment.PackageId}: applied ({runtimePack} {version}, slabs of 16 blocks)."]);
    }

    [TestMethod]
    public void AppliesWithThreadsOnNet10()
    {
        using var app = new MockApp("threads 10");
        var result = app.Build("WasmEnableThreads=true", "MockRuntimePackId=Microsoft.NETCore.App.Runtime.Mono.multithread.browser-wasm").ShouldSucceed();

        AssertAllocator(app);
        result.NotAppliedLines.ShouldBeEmpty();
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("MonoWasmCompactGcMemory=true")]
    public void NeverAppliesWithThreadsOnNet11(string? setting)
    {
        // .NET 11 doesn't support threads on WebAssembly. Writing the property as true, to say that the package is on, doesn't change that.
        using var app = new MockApp("threads 11");
        string[] threads11 = ["WasmEnableThreads=true", "MockRuntimePackId=Microsoft.NETCore.App.Runtime.Mono.multithread.browser-wasm", "MockRuntimePackVersion=11.0.0"];
        var result = app.Build(setting == null ? threads11 : [.. threads11, setting]).ShouldSucceed();

        app.NativeFiles.ShouldBeEmpty();
        app.LinkFlags.ShouldBeEmpty();
        result.NotAppliedLines.ShouldBe([$"{TestEnvironment.PackageId}: not applied: the app uses threads (WasmEnableThreads), which .NET 11 doesn't support on WebAssembly."]);
    }

    [TestMethod]
    [DataRow("10.0.15", true)]
    [DataRow("10.0.16", false)]
    public void AnAppCanKeepItToTheRuntimeVersionsItTested(string version, bool applied)
    {
        // The README's "Runtime Versions": a target in the app's project file, which runs before the package's.
        using var app = new MockApp("pinned", """
            </PropertyGroup>
            <Target Name="KeepCompactGcMemoryToTestedRuntimes" AfterTargets="ResolveFrameworkReferences">
              <PropertyGroup Condition="'@(ResolvedRuntimePack->AnyHaveMetadataValue('NuGetPackageVersion', '10.0.15'))' != 'true'">
                <MonoWasmCompactGcMemory>false</MonoWasmCompactGcMemory>
              </PropertyGroup>
            </Target>
            <PropertyGroup>
            """);

        var result = app.Build($"MockRuntimePackVersion={version}").ShouldSucceed();

        if (applied)
        {
            AssertAllocator(app);
            result.NotAppliedLines.ShouldBeEmpty();
        }
        else
        {
            app.NativeFiles.ShouldBeEmpty();
            result.NotAppliedLines.ShouldBe([$"{TestEnvironment.PackageId}: not applied: MonoWasmCompactGcMemory is 'false'."]);
        }
    }

    [TestMethod]
    public void ImportedTwiceItDecidesOnce()
    {
        using var app = new MockApp("imported twice");
        string targets = Path.Combine(TestEnvironment.ExtractedPackageDirectory, "buildTransitive", TestEnvironment.PackageId + ".targets");
        string import = $"<Import Project=\"{targets}\" />";
        File.WriteAllText(app.ProjectFile, File.ReadAllText(app.ProjectFile).Replace(import, import + import, System.StringComparison.Ordinal));

        var result = app.Build().ShouldSucceed();

        AssertAllocator(app);
        app.LinkFlags.ShouldBe(Wraps);
        result.AppliedLines.Length.ShouldBe(1, result.Output);
        result.Output.ShouldNotContain("CGMEM001");
    }

    [TestMethod]
    public void ImportedFromTwoFilesItWarnsAndUsesTheFirst()
    {
        using var app = new MockApp("two copies");
        string targets = Path.Combine(TestEnvironment.ExtractedPackageDirectory, "buildTransitive", TestEnvironment.PackageId + ".targets");
        string copy = Path.Combine(app.ProjectDirectory, "copy", "buildTransitive", TestEnvironment.PackageId + ".targets");
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.Copy(targets, copy);
        string import = $"<Import Project=\"{targets}\" />";
        File.WriteAllText(app.ProjectFile, File.ReadAllText(app.ProjectFile).Replace(import, import + $"<Import Project=\"{copy}\" />", System.StringComparison.Ordinal));

        var result = app.Build().ShouldSucceed();

        AssertAllocator(app);
        app.LinkFlags.ShouldBe(Wraps);
        result.Output.ShouldContain("warning CGMEM001");
        result.Output.ShouldContain(copy);
    }

    [TestMethod]
    [DataRow("pkg a;b c", true)]
    [DataRow("pkg 100%41", false)]
    public void IncludesThePackagesSourceFromAnOddPathOrSaysWhyNot(string folder, bool works)
    {
        // NuGet's folder can be anywhere. Spaces and ; must work; MSBuild reads %41 as an escaped A, so that stops the build with a message.
        using var app = new MockApp("odd path");
        string package = Path.Combine(app.RootDirectory, folder);
        foreach (string part in new[] { "buildTransitive", "native" })
        {
            Directory.CreateDirectory(Path.Combine(package, part));
            foreach (string file in Directory.GetFiles(Path.Combine(TestEnvironment.ExtractedPackageDirectory, part)))
                File.Copy(file, Path.Combine(package, part, Path.GetFileName(file)));
        }

        string targets = Path.Combine(TestEnvironment.ExtractedPackageDirectory, "buildTransitive", TestEnvironment.PackageId + ".targets");
        string copy = Path.Combine(package, "buildTransitive", TestEnvironment.PackageId + ".targets");
        string escaped = copy.Replace("%", "%25", System.StringComparison.Ordinal).Replace(";", "%3B", System.StringComparison.Ordinal);
        File.WriteAllText(app.ProjectFile, File.ReadAllText(app.ProjectFile).Replace(targets, escaped, System.StringComparison.Ordinal));

        var result = app.Build();

        if (works)
        {
            result.ShouldSucceed();
            string include = File.ReadAllLines(app.NativeFiles.ShouldHaveSingleItem()).Last();
            include.ShouldBe($"#include \"{Path.Combine(package, "native", "singulink_compact_gc_memory.c").Replace('\\', '/')}\"");
        }
        else
        {
            result.Succeeded.ShouldBeFalse(result.Output);
            result.Output.ShouldContain($"error CGMEM003: {TestEnvironment.PackageId}: the package's C source isn't at");
        }
    }

    [TestMethod]
    public void AppliesToBlazorApps()
    {
        using var app = new MockApp("blazor");
        app.Build("UsingMicrosoftNETSdkWebAssembly=", "UsingMicrosoftNETSdkBlazorWebAssembly=true").ShouldSucceed();
        AssertAllocator(app);
    }

    [TestMethod]
    public void CheckedModeLinksTheCheckedAllocator()
    {
        using var app = new MockApp("checked");
        var result = app.Build("MonoWasmCompactGcMemoryChecked=true").ShouldSucceed();

        AssertAllocator(app, checkedMode: true);
        app.LinkFlags.ShouldBe(Wraps);
        result.AppliedLines.Single().ShouldEndWith(", slabs of 16 blocks, checked mode).");
    }

    [TestMethod]
    public void KeepsOtherNativeFilesAndLinkFlags()
    {
        // Another package's native library and flags, as SkiaSharp's WebAssembly package adds them.
        using var app = new MockApp("others", """
            <EmccExtraLDFlags>-s USE_WEBGL2=1</EmccExtraLDFlags>
            </PropertyGroup>
            <ItemGroup>
              <NativeFileReference Include="$(MSBuildProjectDirectory)\other.a" />
            </ItemGroup>
            <PropertyGroup>
            """);

        app.Build().ShouldSucceed();

        app.NativeFiles.Select(Path.GetFileName).ShouldBe(["other.a", "singulink_compact_gc_memory.c"]);
        app.LinkFlags.ShouldBe("-s USE_WEBGL2=1 " + Wraps);
    }

    [TestMethod]
    [DataRow("MonoWasmCompactGcMemory=false", "MonoWasmCompactGcMemory is 'false'")]
    [DataRow("UseMonoRuntime=false", "the app runs on CoreCLR (UseMonoRuntime is false), which allocates its heap differently")]
    [DataRow("MockRuntimePackId=", "the app has no Mono WebAssembly runtime pack")]
    [DataRow("MockRuntimePackVersion=9.0.12", "this version of the package applies to the runtime packs 10.0.* and 11.0.*, and the app has Microsoft.NETCore.App.Runtime.Mono.browser-wasm 9.0.12")]
    [DataRow("MockRuntimePackVersion=12.0.0", "this version of the package applies to the runtime packs 10.0.* and 11.0.*, and the app has Microsoft.NETCore.App.Runtime.Mono.browser-wasm 12.0.0")]
    [DataRow("WasmNativeWorkload=false", "the WebAssembly build tools aren't installed, so the app's native code isn't linked again (install them with 'dotnet workload install wasm-tools', or wasm-tools-net10 for .NET 10 apps with a .NET 11 SDK)")]
    [DataRow("WasmBuildNative=false", "WasmBuildNative is false, so the app's native code isn't linked again")]
    [DataRow("WasmAllowUndefinedSymbols=true", "WasmAllowUndefinedSymbols is true, so a link that lacks one of the runtime functions the allocator wraps wouldn't fail")]
    public void SaysOnceWhyItDoesntApply(string property, string reason)
    {
        using var app = new MockApp("not applied");
        var result = app.Build(property).ShouldSucceed();

        app.NativeFiles.ShouldBeEmpty();
        app.LinkFlags.ShouldBeEmpty();
        result.AppliedLines.ShouldBeEmpty();
        result.NotAppliedLines.ShouldBe([$"{TestEnvironment.PackageId}: not applied: {reason}."]);
    }

    [TestMethod]
    [DataRow("4")]
    [DataRow("8")]
    [DataRow("16")]
    [DataRow("32")]
    [DataRow("64")]
    public void LinksTheSlabSizeTheAppSets(string blocks)
    {
        using var app = new MockApp("slab " + blocks);
        var result = app.Build($"MonoWasmCompactGcMemorySlabBlocks={blocks}").ShouldSucceed();

        AssertAllocator(app, int.Parse(blocks, System.Globalization.CultureInfo.InvariantCulture));
        result.AppliedLines.Single().ShouldEndWith($", slabs of {blocks} blocks).");
    }

    [TestMethod]
    public void CombinesTheSlabSizeWithCheckedMode()
    {
        using var app = new MockApp("slab checked");
        var result = app.Build("MonoWasmCompactGcMemorySlabBlocks=8", "MonoWasmCompactGcMemoryChecked=true").ShouldSucceed();

        AssertAllocator(app, 8, checkedMode: true);
        result.AppliedLines.Single().ShouldEndWith(", slabs of 8 blocks, checked mode).");
    }

    [TestMethod]
    [DataRow("2")]
    [DataRow("12")]
    [DataRow("128")]
    [DataRow("sixteen")]
    public void FailsOnASlabSizeThatIsntOneOfTheAllowedOnes(string blocks)
    {
        using var app = new MockApp("slab invalid");
        var result = app.Build($"MonoWasmCompactGcMemorySlabBlocks={blocks}");

        result.Succeeded.ShouldBeFalse(result.Output);
        result.Output.ShouldContain($"error CGMEM002: {TestEnvironment.PackageId}: MonoWasmCompactGcMemorySlabBlocks must be 4, 8, 16, 32 or 64, not '{blocks}'.");

        // Turned off, the package doesn't look at its other settings.
        app.Build($"MonoWasmCompactGcMemorySlabBlocks={blocks}", "MonoWasmCompactGcMemory=false").ShouldSucceed();
    }

    [TestMethod]
    public void RewritesTheAllocatorsSourceOnlyWhenTheSettingsChange()
    {
        // The SDK relinks when a native file is newer than the link's output: the file changes when a setting does, and only then.
        using var app = new MockApp("incremental");
        app.Build("MonoWasmCompactGcMemorySlabBlocks=16").ShouldSucceed();
        string source = app.NativeFiles.Single();
        var first = File.GetLastWriteTimeUtc(source);

        app.Build("MonoWasmCompactGcMemorySlabBlocks=16").ShouldSucceed();
        File.GetLastWriteTimeUtc(source).ShouldBe(first);

        app.Build("MonoWasmCompactGcMemorySlabBlocks=8").ShouldSucceed();
        File.GetLastWriteTimeUtc(source).ShouldBeGreaterThan(first);
        AssertAllocator(app, 8);
    }

    [TestMethod]
    [DataRow("RuntimeIdentifier=")]
    [DataRow("RuntimeIdentifier=win-x64")]
    [DataRow("UsingMicrosoftNETSdkWebAssembly=")]
    public void IsSilentInOtherProjects(string property)
    {
        using var app = new MockApp("other project");
        var result = app.Build(property).ShouldSucceed();

        app.NativeFiles.ShouldBeEmpty();
        app.LinkFlags.ShouldBeEmpty();
        result.PackageLines.ShouldBeEmpty();
    }

    [TestMethod]
    public void PackageHasTheExpectedFiles()
    {
        string[] files = Directory.GetFiles(TestEnvironment.ExtractedPackageDirectory, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(TestEnvironment.ExtractedPackageDirectory, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith("package/", System.StringComparison.Ordinal) && f != "[Content_Types].xml" && !f.StartsWith("_rels/", System.StringComparison.Ordinal))
            .Order(System.StringComparer.Ordinal)
            .ToArray();

        files.ShouldBe(
        [
            "README.md",
            "Singulink Icon 128x128.png",
            $"{TestEnvironment.PackageId}.nuspec",
            $"build/{TestEnvironment.PackageId}.targets",
            $"buildTransitive/{TestEnvironment.PackageId}.targets",
            $"lib/netstandard2.0/{TestEnvironment.PackageId}.dll",
            $"lib/netstandard2.0/{TestEnvironment.PackageId}.xml",
            "native/singulink_compact_gc_memory.c",
        ],
        ignoreOrder: true);
    }

    /// <summary>
    /// Asserts that the app links the allocator's source with the given settings: a file in the app's intermediate folder that defines them and
    /// includes the package's source, under the package's file name.
    /// </summary>
    private static void AssertAllocator(MockApp app, int blocks = 16, bool checkedMode = false)
    {
        string source = app.NativeFiles.ShouldHaveSingleItem();
        Path.GetFileName(source).ShouldBe("singulink_compact_gc_memory.c");
        source.ShouldStartWith(Path.Combine(app.ProjectDirectory, "obj", "Release") + Path.DirectorySeparatorChar);

        string[] expected =
        [
            "// Generated by Singulink.MonoWasm.CompactGcMemory: the allocator with this app's settings.",
            $"#define CGM_SLAB_PAGES {blocks}",
            .. checkedMode ? new[] { "#define SINGULINK_CGM_CHECKED 1" } : [],
            $"#include \"{NormalSource.Replace('\\', '/')}\"",
        ];

        File.ReadAllLines(source).ShouldBe(expected);
    }
}
