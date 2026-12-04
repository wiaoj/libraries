using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;

const string entryPackage = "Wiaoj.Pagination.AspNetCore";
const string currentFramework = "net11.0";
const string previousFramework = "net10.0";
string[] candidatePackages = [
    "Wiaoj.Preconditions", "Wiaoj.Primitives", "Wiaoj.Http", "Wiaoj.Http.AspNetCore", "Wiaoj.Pagination", entryPackage
];

if (args.Length < 1 || args.Length > 2 || (args.Length == 2 && args[1] is not ("--client" or "--wellknown" or "--signing")))
{
    Console.Error.WriteLine("Usage: dotnet run --file .github/package-smoke/http/Smoke.cs -- <package-directory [--client|--wellknown|--signing]|--self-test>");
    return 2;
}

if (args.Length == 1 && args[0] == "--self-test")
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
        ExpectFailure(() => ReadCandidateVersion(root, "Wiaoj.Http"), "exactly one");
        WriteFixturePackage(root, "Wiaoj.Http", "1.2.3");
        if (ReadCandidateVersion(root, "Wiaoj.Http") != "1.2.3")
            throw new InvalidOperationException("HTTP core and its adapter must resolve as distinct package IDs.");
    }, "wiaoj-smoke-self-test-");
    Console.WriteLine("Package smoke driver self-test passed (no restore or network).");
    return 0;
}

var feed = Path.GetFullPath(args[0]);
var source = Path.GetDirectoryName(SourcePath())!;
var sdkConfiguration = Path.GetFullPath(Path.Combine(source, "..", "..", "..", "global.json"));
if (args.Length == 2 && args[1] == "--wellknown")
{
    const string core = "Wiaoj.WellKnown";
    const string discoveryPackage = "Wiaoj.WellKnown.Discovery";
    const string serverPackage = "Wiaoj.WellKnown.AspNetCore";
    foreach (string wellKnownPackage in new[] { core, discoveryPackage, serverPackage })
    {
        bool coreOnly = wellKnownPackage == core;
        bool discovery = wellKnownPackage == discoveryPackage;
        string[] packages = coreOnly
            ? ["Wiaoj.Preconditions", core]
            : ["Wiaoj.Preconditions", "Wiaoj.Primitives", "Wiaoj.Http", core, wellKnownPackage];
        var packageVersions = packages.ToDictionary(id => id, id => ReadCandidateVersion(feed, id), StringComparer.Ordinal);
        InTemporaryDirectory(root =>
        {
            const string project = "WellKnownPackageSmoke.csproj";
            string consumer = coreOnly ? "WellKnownCoreConsumer.cs"
                : discovery ? "WellKnownDiscoveryConsumer.cs" : "WellKnownServerConsumer.cs";
            File.Copy(Path.Combine(source, project + ".in"), Path.Combine(root, project));
            File.Copy(Path.Combine(source, consumer), Path.Combine(root, "Program.cs"));
            File.Copy(sdkConfiguration, Path.Combine(root, "global.json"));
            string configPath = Path.Combine(root, "NuGet.Config");
            WriteNuGetConfig(configPath, feed, packages);

            var environment = new Dictionary<string, string>
            {
                ["SmokeWellKnownPackage"] = wellKnownPackage,
                ["SmokeWellKnownVersion"] = packageVersions[wellKnownPackage],
                ["SmokePreconditionsVersion"] = packageVersions["Wiaoj.Preconditions"],
                ["SmokePrimitivesVersion"] = coreOnly ? string.Empty : packageVersions["Wiaoj.Primitives"],
                ["NUGET_HTTP_CACHE_PATH"] = Path.Combine(root, "http-cache"),
            };
            RequireSuccess(root, environment, ["restore", project, "--configfile", configPath,
                "--packages", Path.Combine(root, "packages"), "--disable-build-servers", "-m:1"]);
            string assetsPath = Path.Combine(root, "obj", "project.assets.json");
            VerifyAssets(assetsPath, currentFramework, packageVersions);
            if (!coreOnly)
            {
                VerifyPackageDependency(assetsPath, currentFramework, wellKnownPackage, packageVersions[wellKnownPackage], "Wiaoj.Http");
                VerifyPackageDependency(assetsPath, currentFramework, wellKnownPackage, packageVersions[wellKnownPackage], core);
            }
            if (coreOnly || discovery)
            {
                RequireMissingPackage(assetsPath, currentFramework, serverPackage);
                RequireMissingPackage(assetsPath, currentFramework, "Wiaoj.WellKnown.JwtBearer");
                VerifyClientGraph(assetsPath, currentFramework);
            }
            if (!discovery)
                RequireMissingPackage(assetsPath, currentFramework, discoveryPackage);
            if (coreOnly)
            {
                RequireMissingPackage(assetsPath, currentFramework, "Wiaoj.Http");
                RequireMissingPackage(assetsPath, currentFramework, "Microsoft.Extensions.Http");
            }

            RequireSuccess(root, environment,
                ["build", project, "--no-restore", "-c", "Release", "--disable-build-servers", "-m:1"]);
            RequireSuccess(root, environment, [Path.Combine(root, "bin", "Release", currentFramework, "WellKnownPackageSmoke.dll")]);
        }, "wiaoj-wellknown-smoke-");
    }
    return 0;
}

if (args.Length == 2 && args[1] == "--signing")
{
    const string signing = "Wiaoj.Pagination.Signing";
    const string efAdapter = "Wiaoj.Querying.Pagination.EntityFrameworkCore";
    string[] signingPackages = ["Wiaoj.Preconditions", "Wiaoj.Primitives", "Wiaoj.Pagination",
        "Wiaoj.Security.Abstractions", signing];
    VerifySigningConsumer(signing, "Signing", signingPackages, forbidServerGraph: true);
    VerifySigningConsumer(efAdapter, "SigningEf", [.. signingPackages, "Wiaoj.Http",
        "Wiaoj.Pagination.EntityFrameworkCore", "Wiaoj.Querying.Abstractions", "Wiaoj.Querying", efAdapter], forbidServerGraph: false);
    return 0;
}

void VerifySigningConsumer(string entry, string fixture, string[] candidateIds, bool forbidServerGraph)
{
    var candidateVersions = candidateIds.ToDictionary(id => id, id => ReadCandidateVersion(feed, id), StringComparer.Ordinal);
    InTemporaryDirectory(root =>
    {
        var project = fixture + "PackageSmoke.csproj";
        File.Copy(Path.Combine(source, project + ".in"), Path.Combine(root, project));
        File.Copy(Path.Combine(source, fixture + "Consumer.cs"), Path.Combine(root, "Program.cs"));
        File.Copy(sdkConfiguration, Path.Combine(root, "global.json"));
        var configPath = Path.Combine(root, "NuGet.Config");
        WriteNuGetConfig(configPath, feed, candidateIds);
        var environment = new Dictionary<string, string>
        {
            ["SigningConsumerVersion"] = candidateVersions[entry],
            ["NUGET_HTTP_CACHE_PATH"] = Path.Combine(root, "http-cache"),
        };
        RequireSuccess(root, environment, ["restore", project, "--configfile", configPath,
            "--packages", Path.Combine(root, "packages"), "--disable-build-servers", "-m:1"]);
        string assetsPath = Path.Combine(root, "obj", "project.assets.json");
        VerifyAssets(assetsPath, currentFramework, candidateVersions);
        if (forbidServerGraph)
        {
            VerifyClientGraph(assetsPath, currentFramework);
            using var assets = JsonDocument.Parse(File.ReadAllBytes(assetsPath));
            foreach (var item in assets.RootElement.GetProperty("targets").GetProperty(currentFramework).EnumerateObject())
                if (item.Name.StartsWith("Wiaoj.Querying", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Querying leaked into the signing-only graph: {item.Name}.");
        }

        RequireSuccess(root, environment, ["build", project, "--no-restore", "-c", "Release", "--disable-build-servers", "-m:1"]);
        RequireSuccess(root, environment, [Path.Combine(root, "bin", "Release", currentFramework, fixture + "PackageSmoke.dll")]);
    }, "wiaoj-signing-smoke-");
}

if (args.Length == 2)
{
    string[] clientPackages = ["Wiaoj.Preconditions", "Wiaoj.Primitives", "Wiaoj.Http",
        "Wiaoj.Querying.Abstractions", "Wiaoj.Querying", "Wiaoj.Pagination.Client"];
    var clientVersions = clientPackages.ToDictionary(id => id, id => ReadCandidateVersion(feed, id), StringComparer.Ordinal);
    InTemporaryDirectory(root =>
    {
        const string project = "ClientPackageSmoke.csproj";
        File.Copy(Path.Combine(source, project + ".in"), Path.Combine(root, project));
        File.Copy(Path.Combine(source, "ClientConsumer.cs"), Path.Combine(root, "Program.cs"));
        File.Copy(sdkConfiguration, Path.Combine(root, "global.json"));
        string configPath = Path.Combine(root, "NuGet.Config");
        WriteNuGetConfig(configPath, feed, clientPackages);

        var environment = new Dictionary<string, string>
        {
            ["SmokeQueryingVersion"] = clientVersions["Wiaoj.Querying"],
            ["SmokeClientVersion"] = clientVersions["Wiaoj.Pagination.Client"],
            ["NUGET_HTTP_CACHE_PATH"] = Path.Combine(root, "http-cache"),
        };
        RequireSuccess(root, environment, ["restore", project, "--configfile", configPath,
            "--packages", Path.Combine(root, "packages"), "--disable-build-servers", "-m:1"]);
        string assetsPath = Path.Combine(root, "obj", "project.assets.json");
        VerifyAssets(assetsPath, currentFramework, clientVersions);
        VerifyClientGraph(assetsPath, currentFramework);

        RequireSuccess(root, environment,
            ["build", project, "--no-restore", "-c", "Release", "--disable-build-servers", "-m:1"]);
        RequireSuccess(root, environment, [Path.Combine(root, "bin", "Release", currentFramework, "ClientPackageSmoke.dll")]);
    }, "wiaoj-client-smoke-");

    return 0;
}

var versions = candidatePackages.ToDictionary(id => id, id => ReadCandidateVersion(feed, id), StringComparer.Ordinal);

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
    string upstream = Environment.GetEnvironmentVariable("WIAOJ_SMOKE_UPSTREAM_FEED") ?? "https://api.nuget.org/v3/index.json";
    new XDocument(new XElement("configuration",
        new XElement("packageSources",
            new XElement("clear"),
            new XElement("add", new XAttribute("key", "candidate"), new XAttribute("value", feed)),
            new XElement("add", new XAttribute("key", "nuget.org"), new XAttribute("value", upstream))),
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
    foreach (var (id, version) in versions)
    {
        if (!target.TryGetProperty($"{id}/{version}", out var item) ||
            item.GetProperty("type").GetString() != "package")
            throw new InvalidOperationException($"{framework} did not restore {id}/{version} as a package.");
    }
}

static void VerifyPackageDependency(string assetsPath, string framework, string package, string version, string dependency)
{
    using var assets = JsonDocument.Parse(File.ReadAllBytes(assetsPath));
    var target = assets.RootElement.GetProperty("targets").GetProperty(framework);
    if (!target.GetProperty($"{package}/{version}").TryGetProperty("dependencies", out var dependencies) ||
        !dependencies.TryGetProperty(dependency, out _))
        throw new InvalidOperationException($"Expected {package}/{version} to depend on {dependency}.");
}

static void RequireMissingPackage(string assetsPath, string framework, string package)
{
    using var assets = JsonDocument.Parse(File.ReadAllBytes(assetsPath));
    var target = assets.RootElement.GetProperty("targets").GetProperty(framework);
    if (target.EnumerateObject().Any(item => string.Equals(item.Name.Split('/')[0], package, StringComparison.OrdinalIgnoreCase)))
        throw new InvalidOperationException($"Unexpected dependency in isolated package graph: {package}.");
}

static void VerifyClientGraph(string assetsPath, string framework)
{
    using var assets = JsonDocument.Parse(File.ReadAllBytes(assetsPath));
    var target = assets.RootElement.GetProperty("targets").GetProperty(framework);
    foreach (var entry in target.EnumerateObject())
    {
        var name = entry.Name.Split('/')[0];
        if (entry.Value.GetProperty("type").GetString() != "package" ||
            name.StartsWith("Wiaoj.DistributedCounter", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".AspNetCore", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unexpected dependency in standalone client graph: {entry.Name}.");
    }

    var frameworks = assets.RootElement.GetProperty("project").GetProperty("frameworks");
    if (frameworks.GetProperty(framework).TryGetProperty("frameworkReferences", out var references) &&
        references.TryGetProperty("Microsoft.AspNetCore.App", out _))
        throw new InvalidOperationException("The standalone client graph pulled in the ASP.NET Core shared framework.");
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
