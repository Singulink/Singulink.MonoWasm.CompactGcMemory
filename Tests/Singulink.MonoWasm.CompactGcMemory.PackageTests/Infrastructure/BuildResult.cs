using System;
using System.Linq;

namespace Singulink.MonoWasm.CompactGcMemory.PackageTests.Infrastructure;

/// <summary>
/// The result of building a test project.
/// </summary>
internal sealed class BuildResult
{
    public BuildResult(int exitCode, string output)
    {
        ExitCode = exitCode;
        Output = output;
    }

    public int ExitCode { get; }

    public bool Succeeded => ExitCode == 0;

    /// <summary>
    /// Gets the build output, for assertion messages.
    /// </summary>
    public string Output { get; }

    /// <summary>
    /// Gets the package's lines of the build output ("Singulink.MonoWasm.CompactGcMemory: ..."), each once even when MSBuild repeats a line.
    /// </summary>
    public string[] PackageLines => Output.Split('\n')
        .Select(l => l.Trim())
        .Where(l => l.StartsWith(TestEnvironment.PackageId + ": ", StringComparison.Ordinal))
        .ToArray();

    /// <summary>
    /// Gets the package's "not applied" lines.
    /// </summary>
    public string[] NotAppliedLines => PackageLines.Where(l => l.StartsWith(TestEnvironment.PackageId + ": not applied: ", StringComparison.Ordinal)).ToArray();

    /// <summary>
    /// Gets the package's "applied" lines.
    /// </summary>
    public string[] AppliedLines => PackageLines.Where(l => l.StartsWith(TestEnvironment.PackageId + ": applied ", StringComparison.Ordinal)).ToArray();

    /// <summary>
    /// Fails the test with the build's output if the build failed.
    /// </summary>
    public BuildResult ShouldSucceed()
    {
        Succeeded.ShouldBeTrue(Output);
        return this;
    }

    public override string ToString() => Output;
}
