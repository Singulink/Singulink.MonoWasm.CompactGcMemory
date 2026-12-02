using System;
using System.IO;
using System.Linq;
using Singulink.MonoWasm.CompactGcMemory.PackageTests.Infrastructure;

namespace Singulink.MonoWasm.CompactGcMemory.PackageTests;

/// <summary>
/// Real WebAssembly apps with the package from the local feed, built by the .NET SDK and its WebAssembly workloads and run under Node. They're
/// inconclusive when the workload they need isn't installed.
/// </summary>
[TestClass]
public class RealAppTests
{
    [TestMethod]
    [DataRow("net10.0", false)]
    [DataRow("net11.0", false)]
    [DataRow("net10.0", true)]
    [DataRow("net11.0", true)]
    public void ServesTheHeapOfAnAppThatGetsItThroughALibrary(string targetFramework, bool aot)
    {
        NodeRunner.RequireWorkload(targetFramework);
        using var app = new RealApp("served");

        var build = app.Publish(targetFramework, $"RunAOTCompilation={aot}").ShouldSucceed();
        build.AppliedLines.ShouldNotBeEmpty(build.Output);
        build.NotAppliedLines.ShouldBeEmpty(build.Output);

        var (exitCode, output, lines) = app.Run();
        exitCode.ShouldBe(0, output);
        lines["ACTIVE"].ShouldBe("True", output);
        lines["WORKLOAD"].ShouldBe("OK", output);
        lines["CHECKED"].ShouldBe("False", output);
        int.Parse(lines["SERVED"], System.Globalization.CultureInfo.InvariantCulture).ShouldBeGreaterThan(100, output);
    }

    [TestMethod]
    [DataRow("net10.0")]
    [DataRow("net11.0")]
    public void CheckedModeRunsTheWorkload(string targetFramework)
    {
        NodeRunner.RequireWorkload(targetFramework);
        using var app = new RealApp("checked");

        app.Publish(targetFramework, "MonoWasmCompactGcMemoryChecked=true").ShouldSucceed();

        var (exitCode, output, lines) = app.Run();
        exitCode.ShouldBe(0, output);
        output.ShouldContain("Singulink.MonoWasm.CompactGcMemory: checked mode is on");
        lines["ACTIVE"].ShouldBe("True", output);
        lines["CHECKED"].ShouldBe("True", output);
        lines["WORKLOAD"].ShouldBe("OK", output);
    }

    [TestMethod]
    public void ARebuildWithAnotherSlabSizeLinksIt()
    {
        // An incremental publish in the same folders: the changed setting must reach the linked allocator.
        NodeRunner.RequireWorkload("net10.0");
        using var app = new RealApp("slab rebuild");

        foreach (string blocks in new[] { "16", "4" })
        {
            var build = app.Publish("net10.0", $"MonoWasmCompactGcMemorySlabBlocks={blocks}").ShouldSucceed();
            build.AppliedLines.ShouldHaveSingleItem(build.Output).ShouldEndWith($", slabs of {blocks} blocks).");

            var (exitCode, output, lines) = app.Run();
            exitCode.ShouldBe(0, output);
            lines["WORKLOAD"].ShouldBe("OK", output);
            lines["STATS"].ShouldContain($" slabs of {blocks} blocks ", customMessage: output);
        }
    }

    [TestMethod]
    public void WorksBesideAnotherPackageWithNativeCode()
    {
        NodeRunner.RequireWorkload("net10.0");
        using var app = new RealApp("other package");
        app.PackOtherPackage();

        var build = app.Publish("net10.0", "WithOtherPackage=true").ShouldSucceed();
        string related = string.Join("\n", build.Output.Split('\n').Where(l => l.Contains("other_native", StringComparison.Ordinal) || l.Contains("TestPackage", StringComparison.Ordinal)));

        var (exitCode, output, lines) = app.Run();
        exitCode.ShouldBe(0, output);
        lines["ACTIVE"].ShouldBe("True", output);
        lines["OTHER"].ShouldBe("42", output + "\nBuild lines:\n" + related);
    }

    [TestMethod]
    [DataRow("MonoWasmCompactGcMemory=false", "MonoWasmCompactGcMemory is 'false'")]
    [DataRow("WasmBuildNative=false", "WasmBuildNative is false, so the app's native code isn't linked again")]
    public void TurnedOffTheAppRunsWithoutIt(string property, string reason)
    {
        NodeRunner.RequireWorkload("net10.0");
        using var app = new RealApp("off");

        // InvariantGlobalization would make the SDK relink, which WasmBuildNative=false refuses.
        var build = app.Publish("net10.0", property, "InvariantGlobalization=false").ShouldSucceed();
        build.NotAppliedLines.ShouldBe([$"{TestEnvironment.PackageId}: not applied: {reason}."], build.Output);

        var (exitCode, output, lines) = app.Run();
        exitCode.ShouldBe(0, output);
        lines["ACTIVE"].ShouldBe("False", output);
        lines["STATS"].ShouldBe("none", output);
        lines["WORKLOAD"].ShouldBe("OK", output);
    }

    [TestMethod]
    public void WithoutTheWorkloadTheAppBuildsAndRunsAsWithoutThePackage()
    {
        if (NodeRunner.Node == null)
            Assert.Inconclusive("Node isn't on the PATH.");

        using var app = new RealApp("no workload");

        if (NodeRunner.PinSdkWithoutWorkload(app) == null)
            Assert.Inconclusive("Every installed .NET 10 SDK can build the native code of WebAssembly apps (WasmNativeWorkload).");

        var build = app.Publish("net10.0").ShouldSucceed();
        build.NotAppliedLines.ShouldHaveSingleItem(build.Output).ShouldStartWith(
            $"{TestEnvironment.PackageId}: not applied: the WebAssembly build tools aren't installed", customMessage: build.Output);

        var (exitCode, output, lines) = app.Run();
        exitCode.ShouldBe(0, output);
        lines["ACTIVE"].ShouldBe("False", output);
        lines["WORKLOAD"].ShouldBe("OK", output);
    }

    [TestMethod]
    public void AnUncheckedRuntimeVersionBuildsAndRunsWithoutIt()
    {
        if (NodeRunner.Node == null)
            Assert.Inconclusive("Node isn't on the PATH.");

        // .NET 9 apps have the runtime pack 9.0.*: without its workload, they build with the runtime pack as it is.
        using var app = new RealApp("net9");
        var build = app.Publish("net9.0").ShouldSucceed();
        build.NotAppliedLines.ShouldHaveSingleItem(build.Output).ShouldStartWith(
            $"{TestEnvironment.PackageId}: not applied: this version of the package applies to the runtime packs 10.0.* and 11.0.*, and the app has Microsoft.NETCore.App.Runtime.Mono.browser-wasm 9.0.",
            customMessage: build.Output);

        var (exitCode, output, lines) = app.Run();
        exitCode.ShouldBe(0, output);
        lines["ACTIVE"].ShouldBe("False", output);
    }

    [TestMethod]
    public void TheLinkFailsWhenTheRuntimeNoLongerDefinesAWrappedFunction()
    {
        NodeRunner.RequireWorkload("net10.0");
        using var app = new RealApp("renamed");

        // A copy of the package that wraps mono_vfree under a name that no runtime defines: what the package sees if a runtime renames mono_vfree.
        string patched = Path.Combine(app.RootDirectory, "patched-package") + Path.DirectorySeparatorChar;

        foreach (string file in Directory.GetFiles(TestEnvironment.ExtractedPackageDirectory, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(patched, Path.GetRelativePath(TestEnvironment.ExtractedPackageDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        string source = Path.Combine(patched, "native", "singulink_compact_gc_memory.c");
        File.WriteAllText(source, File.ReadAllText(source).Replace("mono_vfree (", "mono_vfree_renamed (", System.StringComparison.Ordinal));
        string targets = Path.Combine(patched, "buildTransitive", TestEnvironment.PackageId + ".targets");
        File.WriteAllText(targets, File.ReadAllText(targets).Replace("--wrap=mono_vfree<", "--wrap=mono_vfree_renamed<", System.StringComparison.Ordinal));

        var build = app.Publish("net10.0", $"PatchedPackageDirectory={patched}");
        build.Succeeded.ShouldBeFalse(build.Output);
        build.Output.ShouldContain("undefined symbol: __real_mono_vfree_renamed");
    }

    [TestMethod]
    public void IsSilentInOtherProjects()
    {
        using var app = new RealApp("console");
        var result = app.RunConsole().ShouldSucceed();
        result.PackageLines.ShouldBeEmpty(result.Output);
        result.Output.ShouldContain("CONSOLE ACTIVE False");
    }
}
