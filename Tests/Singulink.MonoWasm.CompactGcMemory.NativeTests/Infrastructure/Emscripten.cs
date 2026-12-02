using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Singulink.MonoWasm.CompactGcMemory.NativeTests.Infrastructure;

/// <summary>
/// An Emscripten that a .NET WebAssembly workload installed (the <c>Microsoft.NET.Runtime.Emscripten.&lt;version&gt;.*</c> packs), set up as the .NET
/// WebAssembly SDK sets it up, with its own Node.
/// </summary>
internal sealed class Emscripten
{
    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromMinutes(10);

    private static readonly Lazy<IReadOnlyList<Emscripten>> LazyInstalled = new(FindInstalled);

    private Emscripten(string version, string packVersion, string packsDirectory, string rid)
    {
        Version = version;
        PackVersion = packVersion;

        string Pack(string kind) => Path.Combine(packsDirectory, $"Microsoft.NET.Runtime.Emscripten.{version}.{kind}.{rid}", packVersion, "tools");

        string sdk = Pack("Sdk");
        bool windows = OperatingSystem.IsWindows();
        Emcc = Path.Combine(sdk, "emscripten", windows ? "emcc.bat" : "emcc");
        Node = Path.Combine(Pack("Node"), "bin", windows ? "node.exe" : "node");

        Environment = new Dictionary<string, string>
        {
            ["EMSDK_PATH"] = sdk + Path.DirectorySeparatorChar,
            ["DOTNET_EMSCRIPTEN_LLVM_ROOT"] = Path.Combine(sdk, "bin"),
            ["DOTNET_EMSCRIPTEN_BINARYEN_ROOT"] = sdk + Path.DirectorySeparatorChar,
            ["DOTNET_EMSCRIPTEN_NODE_JS"] = Node,
            ["EM_CACHE"] = Path.Combine(Pack("Cache"), "emscripten", "cache"),
            ["EM_FROZEN_CACHE"] = "1",
        };

        if (windows)
        {
            string python = Path.Combine(Pack("Python"), "python.exe");
            Environment["EMSDK_PYTHON"] = python;
            Environment["PYTHONPATH"] = Path.GetDirectoryName(python)!;
            Environment["PYTHONHOME"] = string.Empty;
        }
    }

    /// <summary>
    /// Gets the Emscripten versions that the workloads installed, each with its newest pack.
    /// </summary>
    public static IReadOnlyList<Emscripten> Installed => LazyInstalled.Value;

    /// <summary>
    /// Gets the test data for the tests that run with each Emscripten: its version.
    /// </summary>
    public static IEnumerable<object[]> Versions => Installed.Count > 0 ? Installed.Select(e => new object[] { e.Version }) : [["none"]];

    /// <summary>
    /// Gets the folder of the allocator's C source in the repository.
    /// </summary>
    public static string AllocatorDirectory { get; } = GetMetadata("AllocatorDirectory");

    /// <summary>
    /// Gets the folder of the test programs in the repository.
    /// </summary>
    public static string TestProgramDirectory { get; } = GetMetadata("TestProgramDirectory");

    public string Version { get; }

    public string PackVersion { get; }

    public string Emcc { get; }

    public string Node { get; }

    public Dictionary<string, string> Environment { get; }

    /// <summary>
    /// Gets the Emscripten of that version, or marks the test inconclusive when no workload installed one.
    /// </summary>
    public static Emscripten Get(string version)
    {
        var emscripten = Installed.FirstOrDefault(e => e.Version == version);

        if (emscripten == null)
            Assert.Inconclusive("No .NET WebAssembly workload is installed for the dotnet on PATH, so there's no Emscripten to compile the tests with.");

        return emscripten;
    }

    /// <summary>
    /// Compiles a test program from <see cref="TestProgramDirectory"/> with the allocator's folder on the include path, into a folder of its own.
    /// Returns the JavaScript file to run with Node.
    /// </summary>
    public string Compile(string program, bool threads, bool checkedMode, params string[] extraFlags)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Singulink.MonoWasm.CompactGcMemory.NativeTests", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(directory);
        string output = Path.Combine(directory, Path.GetFileNameWithoutExtension(program) + ".js");

        var arguments = new List<string>
        {
            "-O2", "-g", "-sALLOW_MEMORY_GROWTH=1", "-sMAXIMUM_MEMORY=2147483648", "-sENVIRONMENT=node", "-sEXIT_RUNTIME=1",
            "-I" + AllocatorDirectory, Path.Combine(TestProgramDirectory, program), "-o", output,
        };

        if (threads)
            arguments.AddRange(["-pthread", "-sPTHREAD_POOL_SIZE=8", "-sPROXY_TO_PTHREAD", "-Wno-pthreads-mem-growth"]);

        if (checkedMode)
            arguments.Add("-DSINGULINK_CGM_CHECKED=1");

        arguments.AddRange(extraFlags);

        var (exitCode, text) = Run(Emcc, directory, arguments);
        exitCode.ShouldBe(0, $"emcc {Version} failed:\n{text}");
        return output;
    }

    /// <summary>
    /// Runs a compiled test program with Emscripten's Node.
    /// </summary>
    public (int ExitCode, string Output) RunProgram(string javaScriptFile, params string[] arguments) =>
        Run(Node, Path.GetDirectoryName(javaScriptFile)!, [javaScriptFile, .. arguments]);

    private (int ExitCode, string Output) Run(string fileName, string workingDirectory, IEnumerable<string> arguments)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        foreach (var (name, value) in Environment)
            startInfo.Environment[name] = value;

        startInfo.Environment["PATH"] = string.Join(
            Path.PathSeparator,
            Path.Combine(Environment["EMSDK_PATH"], "emscripten"),
            Environment["DOTNET_EMSCRIPTEN_LLVM_ROOT"],
            System.Environment.GetEnvironmentVariable("PATH"));

        var output = new StringBuilder();
        using var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) => Append(e.Data);
        process.ErrorDataReceived += (_, e) => Append(e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeout = new CancellationTokenSource(ProcessTimeout);

        try
        {
            process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"'{fileName}' didn't finish in {ProcessTimeout}:\n{output}");
        }

        lock (output)
            return (process.ExitCode, output.ToString());

        void Append(string? line)
        {
            if (line != null)
            {
                lock (output)
                    output.AppendLine(line);
            }
        }
    }

    private static string GetMetadata(string key) => typeof(Emscripten).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value!;

    private static IReadOnlyList<Emscripten> FindInstalled()
    {
        string? packs = FindDotnetRoot() is { } root ? Path.Combine(root, "packs") : null;

        if (packs == null || !Directory.Exists(packs))
            return [];

        string rid = (OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux") + "-" +
            (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64");

        var found = new List<Emscripten>();
        const string Prefix = "Microsoft.NET.Runtime.Emscripten.";
        string suffix = $".Sdk.{rid}";

        foreach (string directory in Directory.GetDirectories(packs, Prefix + "*" + suffix))
        {
            string name = Path.GetFileName(directory);
            string version = name[Prefix.Length..^suffix.Length];

            // The newest pack of that Emscripten version, by its version (10.0.15 is after 10.0.9).
            string? packVersion = Directory.GetDirectories(directory)
                .Select(Path.GetFileName)
                .Where(v => System.Version.TryParse(v!.Split('-')[0], out _))
                .OrderByDescending(v => System.Version.Parse(v!.Split('-')[0]))
                .FirstOrDefault();

            if (packVersion != null && File.Exists(Path.Combine(directory, packVersion, "tools", "emscripten", OperatingSystem.IsWindows() ? "emcc.bat" : "emcc")))
                found.Add(new Emscripten(version, packVersion, packs, rid));
        }

        return found.OrderBy(e => System.Version.Parse(e.Version)).ToList();
    }

    private static string? FindDotnetRoot()
    {
        foreach (string variable in new[] { "DOTNET_ROOT", "DOTNET_HOST_PATH" })
        {
            string? value = System.Environment.GetEnvironmentVariable(variable);

            if (string.IsNullOrEmpty(value))
                continue;

            string root = variable == "DOTNET_HOST_PATH" ? Path.GetDirectoryName(value)! : value;

            if (Directory.Exists(Path.Combine(root, "packs")))
                return root;
        }

        foreach (string directory in (System.Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
        {
            string dotnet = Path.Combine(directory, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");

            if (File.Exists(dotnet))
            {
                var info = new FileInfo(dotnet);
                string resolved = info.LinkTarget != null ? Path.GetFullPath(info.LinkTarget, directory) : dotnet;
                return Path.GetDirectoryName(resolved);
            }
        }

        return null;
    }
}
