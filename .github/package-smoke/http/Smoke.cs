using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;

const string entryPackage = "Wiaoj.Pagination.AspNetCore";
const string currentFramework = "net11.0";
const string previousFramework = "net10.0";
string[] candidatePackages = ["Wiaoj.Preconditions", "Wiaoj.Primitives", "Wiaoj.Pagination", entryPackage];

if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: dotnet run --file .github/package-smoke/http/Smoke.cs -- <package-directory|--self-test>");
    return 2;
}

if (args[0] == "--self-test")
{
    InTemporaryDirectory(root =>
    {
        WriteFixturePackage(root, "Wiaoj.Pagination", "1.2.3");
        WriteFixturePackage(root, entryPackage, "1.2.3");
        if (ReadCandidateVersion(root, "Wiaoj.Pagination") != "1.2.3")
            throw new InvalidOperationException("An exact package ID must win over a longer ID.");

        WriteFixturePackage(root, "Wiaoj.Pagination", "1.2.4");
        ExpectFailure(() => ReadCandidateVersion(root, "Wiaoj.Pagination"), "exactly one");
        ExpectFailure(() => ReadCandidateVersion(root, "Wiaoj.Primitives"), "exactly one");
        WriteFixturePackage(root, "Wiaoj.Http.AspNetCore", "1.2.3");
        ExpectFailure(() => ValidateFeed(root), "Unpublished HTTP package");
    }, "wiaoj-smoke-self-test-");
    Console.WriteLine("Package smoke driver self-test passed (no restore or network).");
    return 0;
}

var feed = Path.GetFullPath(args[0]);
ValidateFeed(feed);
var versions = candidatePackages.ToDictionary(id => id, id => ReadCandidateVersion(feed, id), StringComparer.Ordinal);
var source = Path.GetDirectoryName(SourcePath())!;
var sdkConfiguration = Path.GetFullPath(Path.Combine(source, "..", "..", "..", "global.json"));

InTemporaryDirectory(root =>
{
    const string project = "HttpPackageSmoke.csproj";
    File.Copy(Path.Combine(source, project + ".in"), Path.Combine(root, project));
    File.Copy(Path.Combine(source, "PaginationConsumer.cs"), Path.Combine(root, "Program.cs"));
    File.Copy(sdkConfiguration, Path.Combine(root, "global.json"));

    var configPath = Path.Combine(root, "NuGet.Config");
    WriteNuGetConfig(configPath, feed, candidatePackages);
    var environment = new Dictionary<string, string>
    {
        ["SmokePackageId"] = entryPackage,
        ["SmokePackageVersion"] = versions[entryPackage],
        ["NUGET_HTTP_CACHE_PATH"] = Path.Combine(root, "http-cache"),
    };
    string[] restore = ["restore", project, "--configfile", configPath,
        "--packages", Path.Combine(root, "packages"), "--disable-build-servers", "-m:1"];

    RequireSuccess(root, environment, restore);
    VerifyAssets(Path.Combine(root, "obj", "project.assets.json"), currentFramework, versions);
    RequireSuccess(root, environment,
        ["build", project, "--no-restore", "-c", "Release", "-f", currentFramework, "--disable-build-servers", "-m:1"]);
    RequireSuccess(root, environment, [Path.Combine(root, "bin", "Release", currentFramework, "HttpPackageSmoke.dll")]);

    var incompatible = RunDotnet(root, environment, [.. restore, "-p:TargetFramework=" + previousFramework]);
    if (incompatible.ExitCode == 0 ||
        !incompatible.Output.Split('\n').Any(line =>
            line.Contains("NU1202", StringComparison.Ordinal) &&
            line.Contains("Package " + entryPackage + " " + versions[entryPackage] + " ", StringComparison.OrdinalIgnoreCase)))
        throw new InvalidOperationException($"Expected NU1202 for {entryPackage} on {previousFramework}:{Environment.NewLine}{incompatible.Output}");
    Console.WriteLine($"{previousFramework} rejected {entryPackage} as expected (NU1202).");
}, "wiaoj-http-smoke-");

return 0;

static string SourcePath([CallerFilePath] string path = "") => path;

static void ValidateFeed(string feed)
{
    foreach (var path in Directory.EnumerateFiles(feed, "*.nupkg"))
    {
        if (Path.GetFileName(path).StartsWith("Wiaoj.Http.", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unpublished HTTP package in candidate feed: {Path.GetFileName(path)}");
    }
}

static string ReadCandidateVersion(string feed, string package)
{
    var matches = new List<string>();
    foreach (var path in Directory.EnumerateFiles(feed, $"{package}.*.nupkg"))
    {
        using var archive = ZipFile.OpenRead(path);
        if (archive.GetEntry(package + ".nuspec") is not { } entry)
            continue;

        using var stream = entry.Open();
        var root = XDocument.Load(stream).Root!;
        var metadata = root.Element(root.Name.Namespace + "metadata");
        var version = (string?)metadata?.Element(root.Name.Namespace + "version");
        if (string.IsNullOrWhiteSpace(version))
            throw new InvalidOperationException($"Missing version in {Path.GetFileName(path)}.");
        matches.Add(version);
    }
    return matches.Count == 1
        ? matches[0]
        : throw new InvalidOperationException($"Expected exactly one packed candidate for {package}; found {matches.Count}.");
}

static void WriteNuGetConfig(string path, string feed, string[] packageIds)
{
    new XDocument(new XElement("configuration",
        new XElement("packageSources",
            new XElement("clear"),
            new XElement("add", new XAttribute("key", "candidate"), new XAttribute("value", feed)),
            new XElement("add", new XAttribute("key", "nuget.org"), new XAttribute("value", "https://api.nuget.org/v3/index.json"))),
        new XElement("packageSourceMapping",
            new XElement("packageSource", new XAttribute("key", "candidate"),
                packageIds.Select(id => new XElement("package", new XAttribute("pattern", id)))),
            new XElement("packageSource", new XAttribute("key", "nuget.org"),
                new XElement("package", new XAttribute("pattern", "*"))))))
        .Save(path);
}

static void VerifyAssets(string assetsPath, string framework, Dictionary<string, string> versions)
{
    using var assets = JsonDocument.Parse(File.ReadAllBytes(assetsPath));
    var target = assets.RootElement.GetProperty("targets").GetProperty(framework);
    foreach (var library in target.EnumerateObject())
    {
        var id = library.Name.Split('/')[0];
        if (id.Equals("Wiaoj.Http", StringComparison.OrdinalIgnoreCase) ||
            id.Equals("Wiaoj.Http.AspNetCore", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{framework} restored an unpublished HTTP dependency.");
    }
    foreach (var (id, version) in versions)
    {
        if (!target.TryGetProperty($"{id}/{version}", out var item) ||
            item.GetProperty("type").GetString() != "package")
            throw new InvalidOperationException($"{framework} did not restore {id}/{version} as a package.");
    }
}

static void RequireSuccess(string directory, Dictionary<string, string> environment, string[] arguments)
{
    var result = RunDotnet(directory, environment, arguments);
    Console.Write(result.Output);
    if (result.ExitCode != 0)
        throw new InvalidOperationException($"dotnet {arguments[0]} exited with code {result.ExitCode}.");
}

static (int ExitCode, string Output) RunDotnet(
    string directory, Dictionary<string, string> environment, string[] arguments)
{
    var start = new ProcessStartInfo("dotnet")
    {
        WorkingDirectory = directory,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    };
    foreach (var argument in arguments)
        start.ArgumentList.Add(argument);
    foreach (var (key, value) in environment)
        start.Environment[key] = value;

    using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start dotnet.");
    var output = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    return (process.ExitCode, output.GetAwaiter().GetResult() + Environment.NewLine + errors.GetAwaiter().GetResult());
}

static void InTemporaryDirectory(Action<string> action, string prefix)
{
    var root = Directory.CreateTempSubdirectory(prefix);
    try
    {
        action(root.FullName);
    }
    finally
    {
        root.Delete(recursive: true);
    }
}

static void WriteFixturePackage(string feed, string id, string version)
{
    using var archive = ZipFile.Open(Path.Combine(feed, $"{id}.{version}.nupkg"), ZipArchiveMode.Create);
    using var stream = archive.CreateEntry(id + ".nuspec").Open();
    XNamespace ns = "http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd";
    new XDocument(new XElement(ns + "package",
        new XElement(ns + "metadata", new XElement(ns + "id", id), new XElement(ns + "version", version))))
        .Save(stream);
}

static void ExpectFailure(Action action, string expected)
{
    try
    {
        action();
    }
    catch (InvalidOperationException error) when (error.Message.Contains(expected, StringComparison.Ordinal))
    {
        return;
    }
    throw new InvalidOperationException($"Expected failure containing '{expected}'.");
}
