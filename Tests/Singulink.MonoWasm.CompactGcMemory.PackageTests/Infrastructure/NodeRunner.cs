using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Singulink.MonoWasm.CompactGcMemory.PackageTests.Infrastructure;

/// <summary>
/// Finds Node and the WebAssembly workloads that the real apps need.
/// </summary>
internal static class NodeRunner
{
    private static readonly Lazy<string?> LazyNode = new(FindNode);

    private static readonly Lazy<string> LazyWorkloads = new(() => BuildRunner.Run("dotnet", TestEnvironment.RootDirectory, ["workload", "list"]).Output);

    private static readonly Lazy<string> LazySdks = new(() => BuildRunner.Run("dotnet", TestEnvironment.RootDirectory, ["--list-sdks"]).Output);

    /// <summary>
    /// Gets the Node on the PATH, or <see langword="null"/>.
    /// </summary>
    public static string? Node => LazyNode.Value;

    /// <summary>
    /// Gets the flags that Node needs to run the apps: .NET 11 apps use WebAssembly's exception references, which Node 22 only runs behind a flag.
    /// </summary>
    public static IReadOnlyList<string> Flags { get; } = NodeMajorVersion() is >= 22 and < 24 ? ["--experimental-wasm-exnref"] : [];

    /// <summary>
    /// Marks the test inconclusive unless the newest .NET SDK can build WebAssembly apps of the target framework with native relinking: .NET 11 apps
    /// need a .NET 11 SDK and its wasm-tools workload; .NET 10 apps need wasm-tools of a .NET 10 SDK or wasm-tools-net10 of a .NET 11 SDK.
    /// </summary>
    public static void RequireWorkload(string targetFramework)
    {
        if (Node == null)
            Assert.Inconclusive("Node isn't on the PATH.");

        string workloads = LazyWorkloads.Value;
        bool hasSdk11 = LazySdks.Value.Split('\n').Any(l => l.StartsWith("11.", StringComparison.Ordinal));
        bool hasWasmTools = workloads.Split('\n').Any(l => l.TrimStart().StartsWith("wasm-tools ", StringComparison.Ordinal));
        bool hasWasmTools10 = workloads.Split('\n').Any(l => l.TrimStart().StartsWith("wasm-tools-net10 ", StringComparison.Ordinal));

        bool available = targetFramework switch
        {
            "net11.0" => hasSdk11 && hasWasmTools,
            "net10.0" => hasSdk11 ? hasWasmTools10 : hasWasmTools,
            _ => false,
        };

        if (!available)
            Assert.Inconclusive($"The newest .NET SDK of the dotnet on PATH has no WebAssembly workload for {targetFramework} apps.");
    }

    /// <summary>
    /// Pins the app to an installed .NET 10 SDK that can't build the native code of WebAssembly apps, and returns its version, or returns <see
    /// langword="null"/>: the SDK that builds the app as on a machine without the WebAssembly build tools.
    /// </summary>
    /// <remarks>
    /// The SDK's own view decides (<c>WasmNativeWorkload</c>, evaluated for the app), not <c>dotnet workload list</c>: an SDK whose feature band
    /// has no workload installed still builds native code when another SDK installed the WebAssembly packs that its manifests ask for into the
    /// same .NET folder, as a .NET 11 SDK's wasm-tools-net10 does for a .NET 10.0.1xx SDK.
    /// </remarks>
    public static string? PinSdkWithoutWorkload(RealApp app)
    {
        foreach (string line in LazySdks.Value.Split('\n'))
        {
            string version = line.Split(' ')[0].Trim();

            if (!version.StartsWith("10.0.", StringComparison.Ordinal))
                continue;

            app.PinSdk(version);
            var (exitCode, output) = BuildRunner.Run("dotnet", app.RootDirectory,
                ["msbuild", app.AppProject, "-getProperty:WasmNativeWorkload", "-p:AppTfm=net10.0", $"-p:PackageUnderTestVersion={TestEnvironment.PackageVersion}"]);

            if (exitCode == 0 && !output.Split('\n').Any(l => l.Trim() == "true"))
                return version;
        }

        return null;
    }

    private static int? NodeMajorVersion()
    {
        if (Node == null)
            return null;

        string version = BuildRunner.Run(Node, Path.GetTempPath(), ["--version"]).Output.Trim().TrimStart('v');
        return int.TryParse(version.Split('.')[0], out int major) ? major : null;
    }

    private static string? FindNode()
    {
        string name = OperatingSystem.IsWindows() ? "node.exe" : "node";

        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator)
            .Select(d => Path.Combine(d, name))
            .FirstOrDefault(File.Exists);
    }
}
