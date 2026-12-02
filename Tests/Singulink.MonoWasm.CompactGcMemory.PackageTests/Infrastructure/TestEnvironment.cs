using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace Singulink.MonoWasm.CompactGcMemory.PackageTests.Infrastructure;

/// <summary>
/// Sets up the folder of this test run: the package built from this repository, extracted for the mock apps and in a local feed for restores, and the
/// mock SDK (<c>MockSdk.targets</c>).
/// </summary>
[TestClass]
public static class TestEnvironment
{
    /// <summary>
    /// The ID of the package built from this repository.
    /// </summary>
    public const string PackageId = "Singulink.MonoWasm.CompactGcMemory";

    // The real path: on macOS, the temporary folder (/var/folders/...) is behind a symbolic link (/var -> /private/var). A build started there gets
    // the real path as its working directory, so relative project references resolve to /private/var/... while the app's own path stays
    // /var/...; NuGet's restore then doesn't match the library project to the app's reference, and the library's packages don't reach the app.
    private static readonly string BaseDirectory = Path.Combine(GetRealPath(Path.GetTempPath()), "Singulink.MonoWasm.CompactGcMemory.PackageTests");

    private static string? _rootDirectory;

    /// <summary>
    /// Gets the folder that the package built from this repository is in (bin/&lt;configuration&gt; of its project).
    /// </summary>
    public static string PackageDirectory { get; } = GetMetadata("PackageDirectory");

    /// <summary>
    /// Gets the folder of the real apps' sources in the repository.
    /// </summary>
    public static string TestAppDirectory { get; } = GetMetadata("TestAppDirectory");

    /// <summary>
    /// Gets the version of the package: the product version of its assembly, without the commit.
    /// </summary>
    public static string PackageVersion { get; } = FileVersionInfo
        .GetVersionInfo(Path.Combine(PackageDirectory, "netstandard2.0", PackageId + ".dll")).ProductVersion!.Split('+')[0];

    /// <summary>
    /// Gets the package file.
    /// </summary>
    public static string PackageFile => Path.Combine(PackageDirectory, $"{PackageId}.{PackageVersion}.nupkg");

    /// <summary>
    /// Gets the folder of this test run, which the test projects are created in.
    /// </summary>
    public static string RootDirectory => _rootDirectory ?? throw new InvalidOperationException("The test environment isn't set up.");

    /// <summary>
    /// Gets the folder the package is extracted to, whose build files the mock apps import as NuGet would.
    /// </summary>
    public static string ExtractedPackageDirectory => Path.Combine(RootDirectory, "package");

    /// <summary>
    /// Gets the local feed: the package built from this repository, and the packages that tests pack.
    /// </summary>
    public static string FeedDirectory => Path.Combine(RootDirectory, "feed");

    /// <summary>
    /// Gets the NuGet global packages folder of this run (<c>NUGET_PACKAGES</c>), which keeps the package out of the user's.
    /// </summary>
    public static string PackagesDirectory => Path.Combine(RootDirectory, "packages");

    /// <summary>
    /// Gets the mock SDK, which the mock apps import.
    /// </summary>
    public static string MockSdkFile => Path.Combine(RootDirectory, "MockSdk.targets");

    /// <summary>
    /// Gets a value indicating whether the test projects are kept after the run (<c>CGM_KEEP_TEST_FILES=1</c>), to look at their build logs.
    /// </summary>
    public static bool KeepTestFiles => Environment.GetEnvironmentVariable("CGM_KEEP_TEST_FILES") == "1";

    [AssemblyInitialize]
    public static void Initialize(TestContext context)
    {
        // Runs that were killed don't clean up after themselves.
        if (Directory.Exists(BaseDirectory))
        {
            foreach (var directory in new DirectoryInfo(BaseDirectory).GetDirectories().Where(d => d.CreationTimeUtc < DateTime.UtcNow.AddDays(-1)))
                TryDeleteDirectory(directory.FullName);
        }

        _rootDirectory = Path.Combine(BaseDirectory, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(FeedDirectory);

        ExtractPackage();
        File.Copy(PackageFile, Path.Combine(FeedDirectory, Path.GetFileName(PackageFile)));
        File.WriteAllText(MockSdkFile, MockSdk);

        // Keeps the test projects from using files in folders above them, and turns off warnings that depend on the SDK or the network rather than on
        // the test.
        string buildProps = """
            <Project>
              <PropertyGroup>
                <CheckEolTargetFramework>false</CheckEolTargetFramework>
                <NuGetAudit>false</NuGetAudit>
              </PropertyGroup>
            </Project>
            """;

        File.WriteAllText(Path.Combine(RootDirectory, "Directory.Build.props"), buildProps);
        File.WriteAllText(Path.Combine(RootDirectory, "Directory.Build.targets"), "<Project />");
        File.WriteAllText(Path.Combine(RootDirectory, "Directory.Packages.props"), "<Project />");

        // NuGet merges this with the user's configuration, so it clears anything that could get in the way. Source mapping keeps a published package
        // with the same version from being used.
        string nugetConfig = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <config>
                <add key="signatureValidationMode" value="accept" />
              </config>
              <packageSources>
                <clear />
                <add key="local" value="{FeedDirectory}" />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
              <disabledPackageSources>
                <clear />
              </disabledPackageSources>
              <packageSourceMapping>
                <clear />
                <packageSource key="local">
                  <package pattern="{PackageId}" />
                  <package pattern="TestPackage.*" />
                </packageSource>
                <packageSource key="nuget.org">
                  <package pattern="*" />
                </packageSource>
              </packageSourceMapping>
            </configuration>
            """;

        File.WriteAllText(Path.Combine(RootDirectory, "nuget.config"), nugetConfig);
    }

    [AssemblyCleanup]
    public static void Cleanup()
    {
        if (_rootDirectory != null && !KeepTestFiles)
            TryDeleteDirectory(_rootDirectory);
    }

    /// <summary>
    /// Deletes a folder if it exists, retrying for a while if files are still in use (by build processes that are exiting, for example).
    /// </summary>
    public static void TryDeleteDirectory(string path)
    {
        for (int attempt = 1; Directory.Exists(path) && attempt <= 10; attempt++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(500);
            }
        }
    }

    /// <summary>
    /// Returns the path with every symbolic link in it resolved.
    /// </summary>
    private static string GetRealPath(string path)
    {
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full)!;
        string result = root;

        foreach (string part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            string next = Path.Combine(result, part);
            var info = new DirectoryInfo(next);
            result = info.Exists && info.LinkTarget != null ? Path.GetFullPath(info.LinkTarget, result) : next;
        }

        return result;
    }

    private static string GetMetadata(string key) =>
        typeof(TestEnvironment).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value!;

    private static void ExtractPackage()
    {
        using var package = ZipFile.OpenRead(PackageFile);

        foreach (var entry in package.Entries.Where(e => e.Name.Length > 0))
        {
            string path = Path.GetFullPath(Path.Combine(ExtractedPackageDirectory, entry.FullName));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path);
        }
    }

    /// <summary>
    /// The parts of the .NET SDK and the .NET WebAssembly SDK that the package depends on: ResolveFrameworkReferences, which resolves the runtime pack
    /// (here from MockRuntimePackId and MockRuntimePackVersion) as ResolvedRuntimePack items with their NuGetPackageId and NuGetPackageVersion, and
    /// the native link's inputs, NativeFileReference items and EmccExtraLDFlags, which _MockRecord writes to obj/mock/ after the build.
    /// </summary>
    private static readonly string MockSdk = """
        <Project>
          <Target Name="Build" DependsOnTargets="ResolveFrameworkReferences;_MockRecord" />

          <Target Name="ResolveFrameworkReferences">
            <ItemGroup>
              <ResolvedRuntimePack Include="Microsoft.NETCore.App" NuGetPackageId="$(MockRuntimePackId)" NuGetPackageVersion="$(MockRuntimePackVersion)"
                                   Condition="'$(MockRuntimePackId)' != ''" />
            </ItemGroup>
          </Target>

          <Target Name="_MockRecord">
            <MakeDir Directories="$(MSBuildProjectDirectory)\obj\mock" />
            <WriteLinesToFile File="$(MSBuildProjectDirectory)\obj\mock\native-files.txt" Lines="@(NativeFileReference->'%(FullPath)')" Overwrite="true" />
            <WriteLinesToFile File="$(MSBuildProjectDirectory)\obj\mock\link-flags.txt" Lines="$(EmccExtraLDFlags)" Overwrite="true" />
          </Target>
        </Project>
        """;
}
