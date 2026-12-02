using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Singulink.MonoWasm.CompactGcMemory.PackageTests.Infrastructure;

/// <summary>
/// A WebAssembly app that imports the package's build files as NuGet does, after the mock SDK (see <see cref="TestEnvironment.MockSdkFile"/>), in a
/// folder of its own with a space in its name. By default it looks like an app of the .NET WebAssembly SDK on the Mono runtime pack 10.0.15, with the
/// WebAssembly build tools installed; global properties change that.
/// </summary>
internal sealed class MockApp : IDisposable
{
    public MockApp(string name, string projectProperties = "")
    {
        RootDirectory = Path.Combine(TestEnvironment.RootDirectory, $"{name}-{Guid.NewGuid().ToString("N")[..8]}");
        ProjectDirectory = Path.Combine(RootDirectory, "mock app");
        Directory.CreateDirectory(ProjectDirectory);

        string targets = Path.Combine(TestEnvironment.ExtractedPackageDirectory, "buildTransitive", TestEnvironment.PackageId + ".targets");
        string project = $"""
            <Project>
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <RuntimeIdentifier>browser-wasm</RuntimeIdentifier>
                <UsingMicrosoftNETSdkWebAssembly>true</UsingMicrosoftNETSdkWebAssembly>
                <IntermediateOutputPath>obj\Release\</IntermediateOutputPath>
                <WasmNativeWorkload>true</WasmNativeWorkload>
                <MockRuntimePackId>Microsoft.NETCore.App.Runtime.Mono.browser-wasm</MockRuntimePackId>
                <MockRuntimePackVersion>10.0.15</MockRuntimePackVersion>
                {projectProperties}
              </PropertyGroup>

              <Import Project="{TestEnvironment.MockSdkFile}" />
              <Import Project="{targets}" />
            </Project>
            """;

        File.WriteAllText(ProjectFile, project);
    }

    public string RootDirectory { get; }

    public string ProjectDirectory { get; }

    public string ProjectFile => Path.Combine(ProjectDirectory, "App.proj");

    /// <summary>
    /// Gets the full paths of the NativeFileReference items after the build.
    /// </summary>
    public IReadOnlyList<string> NativeFiles => ReadMockFile("native-files.txt");

    /// <summary>
    /// Gets EmccExtraLDFlags after the build.
    /// </summary>
    public string LinkFlags => string.Join(" ", ReadMockFile("link-flags.txt"));

    /// <summary>
    /// Builds the app with the given global properties ("Name=Value").
    /// </summary>
    public BuildResult Build(params string[] properties) =>
        BuildRunner.MSBuild(ProjectFile, ProjectDirectory, ["-t:Build", .. properties.Select(p => "-p:" + p)]);

    public void Dispose() => TestEnvironment.TryDeleteDirectory(RootDirectory);

    private string[] ReadMockFile(string name)
    {
        string path = Path.Combine(ProjectDirectory, "obj", "mock", name);
        File.Exists(path).ShouldBeTrue($"The mock build didn't record its native link: {name} is missing.");
        return File.ReadAllLines(path).Where(l => l.Length > 0).ToArray();
    }
}
