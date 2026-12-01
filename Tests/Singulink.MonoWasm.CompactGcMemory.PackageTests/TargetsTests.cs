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

    private static string CheckedSource => Path.Combine(TestEnvironment.ExtractedPackageDirectory, "native", "checked", "singulink_compact_gc_memory.c");

    [TestMethod]
    [DataRow("Microsoft.NETCore.App.Runtime.Mono.browser-wasm", "10.0.0")]
    [DataRow("Microsoft.NETCore.App.Runtime.Mono.browser-wasm", "10.0.15")]
    [DataRow("Microsoft.NETCore.App.Runtime.Mono.multithread.browser-wasm", "10.0.15")]
    [DataRow("Microsoft.NETCore.App.Runtime.Mono.browser-wasm", "11.0.0")]
    [DataRow("Microsoft.NETCore.App.Runtime.Mono.multithread.browser-wasm", "11.0.3")]
    public void AppliesToMonoAppsOfCheckedRuntimes(string runtimePack, string version)
    {
        using var app = new MockApp("applies");
        var result = app.Build($"MockRuntimePackId={runtimePack}", $"MockRuntimePackVersion={version}").ShouldSucceed();

        app.NativeFiles.ShouldBe([NormalSource]);
        app.LinkFlags.ShouldBe(Wraps);
        result.NotAppliedLines.ShouldBeEmpty();
        result.AppliedLines.ShouldBe([$"{TestEnvironment.PackageId}: applied ({runtimePack} {version})."]);
    }

    [TestMethod]
    public void AppliesWithThreadsOnNet10()
    {
        using var app = new MockApp("threads 10");
        var result = app.Build("WasmEnableThreads=true", "MockRuntimePackId=Microsoft.NETCore.App.Runtime.Mono.multithread.browser-wasm").ShouldSucceed();

        app.NativeFiles.ShouldBe([NormalSource]);
        result.NotAppliedLines.ShouldBeEmpty();
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("MonoWasmCompactGcMemory=true")]
    public void NeverAppliesWithThreadsOnNet11(string? setting)
    {
        // Writing the property as true, to say that the package is on, must not opt into what couldn't be proven.
        using var app = new MockApp("threads 11");
        string[] threads11 = ["WasmEnableThreads=true", "MockRuntimePackId=Microsoft.NETCore.App.Runtime.Mono.multithread.browser-wasm", "MockRuntimePackVersion=11.0.0"];
        var result = app.Build(setting == null ? threads11 : [.. threads11, setting]).ShouldSucceed();

        app.NativeFiles.ShouldBeEmpty();
        app.LinkFlags.ShouldBeEmpty();
        result.NotAppliedLines.ShouldBe([$"{TestEnvironment.PackageId}: not applied: it doesn't apply to apps with threads (WasmEnableThreads) on .NET 11, where it couldn't be proven: the runtime's own threaded runs fail there without the package too."]);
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
            app.NativeFiles.ShouldBe([NormalSource]);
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

        app.NativeFiles.ShouldBe([NormalSource]);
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

        app.NativeFiles.ShouldBe([NormalSource]);
        app.LinkFlags.ShouldBe(Wraps);
        result.Output.ShouldContain("warning CGMEM001");
        result.Output.ShouldContain(copy);
    }

    [TestMethod]
    public void AppliesToBlazorApps()
    {
        using var app = new MockApp("blazor");
        app.Build("UsingMicrosoftNETSdkWebAssembly=", "UsingMicrosoftNETSdkBlazorWebAssembly=true").ShouldSucceed();
        app.NativeFiles.ShouldBe([NormalSource]);
    }

    [TestMethod]
    public void CheckedModeLinksTheCheckedAllocator()
    {
        using var app = new MockApp("checked");
        var result = app.Build("MonoWasmCompactGcMemoryChecked=true").ShouldSucceed();

        app.NativeFiles.ShouldBe([CheckedSource]);
        app.LinkFlags.ShouldBe(Wraps);
        result.AppliedLines.Single().ShouldEndWith(", checked mode).");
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
            "native/checked/singulink_compact_gc_memory.c",
            "native/singulink_compact_gc_memory.c",
        ],
        ignoreOrder: true);
    }
}
