using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Singulink.MonoWasm.CompactGcMemory.PackageTests.Infrastructure;

/// <summary>
/// A copy of the real test apps (<see cref="TestEnvironment.TestAppDirectory"/>) in a folder of its own: a WebAssembly app of the .NET WebAssembly
/// SDK that gets the package from the local feed through a library project, and runs under Node.
/// </summary>
internal sealed partial class RealApp : IDisposable
{
    public RealApp(string name)
    {
        RootDirectory = Path.Combine(TestEnvironment.RootDirectory, $"{name}-{Guid.NewGuid().ToString("N")[..8]}");
        CopyDirectory(TestEnvironment.TestAppDirectory, RootDirectory);
    }

    public string RootDirectory { get; }

    public string AppProject => Path.Combine(RootDirectory, "App", "App.csproj");

    public string PublishDirectory => Path.Combine(RootDirectory, "publish");

    /// <summary>
    /// Pins the .NET SDK that builds the app (a global.json beside the projects).
    /// </summary>
    public void PinSdk(string version) =>
        File.WriteAllText(Path.Combine(RootDirectory, "global.json"), $$"""{ "sdk": { "version": "{{version}}", "rollForward": "disable" } }""");

    /// <summary>
    /// Publishes the app for the target framework, with the given global properties ("Name=Value").
    /// </summary>
    public BuildResult Publish(string targetFramework, params string[] properties)
    {
        var (exitCode, output) = BuildRunner.Run("dotnet", RootDirectory,
        [
            "publish", AppProject, "-c", "Release", "-o", PublishDirectory, "-nologo", "-v:n", "-clp:NoSummary", "-tl:off", "-nr:false",
            "-bl:" + Path.Combine(RootDirectory, "publish.binlog"),
            $"-p:AppTfm={targetFramework}", $"-p:PackageUnderTestVersion={TestEnvironment.PackageVersion}", .. properties.Select(p => "-p:" + p),
        ]);

        return new BuildResult(exitCode, output);
    }

    /// <summary>
    /// Builds and runs the console project, which isn't a WebAssembly app.
    /// </summary>
    public BuildResult RunConsole()
    {
        var (exitCode, output) = BuildRunner.Run("dotnet", RootDirectory,
        [
            "run", "--project", Path.Combine(RootDirectory, "Console", "Console.csproj"), "-c", "Release", "-v:n", "-tl:off",
            $"-p:PackageUnderTestVersion={TestEnvironment.PackageVersion}",
        ]);

        return new BuildResult(exitCode, output);
    }

    /// <summary>
    /// Packs the other package (TestPackage.OtherNative) into the local feed.
    /// </summary>
    public void PackOtherPackage()
    {
        var (exitCode, output) = BuildRunner.Run("dotnet", RootDirectory,
            ["pack", Path.Combine(RootDirectory, "OtherPackage", "TestPackage.OtherNative.csproj"), "-c", "Release", "-o", TestEnvironment.FeedDirectory, "-nologo"]);

        exitCode.ShouldBe(0, output);
    }

    /// <summary>
    /// Runs the published app under Node and returns its "APP" lines as a dictionary (the first word after APP is the key).
    /// </summary>
    public (int ExitCode, string Output, Dictionary<string, string> Lines) Run()
    {
        string wwwroot = Path.Combine(PublishDirectory, "wwwroot");
        string node = NodeRunner.Node ?? throw new AssertInconclusiveException("Node isn't on the PATH.");
        var (exitCode, output) = BuildRunner.Run(node, wwwroot, [.. NodeRunner.Flags, "main.mjs"]);

        var lines = AppLineRegex().Matches(output).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value.TrimEnd('\r'));
        return (exitCode, output, lines);
    }

    public void Dispose()
    {
        if (!TestEnvironment.KeepTestFiles)
            TestEnvironment.TryDeleteDirectory(RootDirectory);
    }

    private static void CopyDirectory(string source, string destination)
    {
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);

            if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(p => p is "bin" or "obj"))
                continue;

            string target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    [GeneratedRegex(@"^APP (\S+) ?(.*)$", RegexOptions.Multiline)]
    private static partial Regex AppLineRegex();
}
