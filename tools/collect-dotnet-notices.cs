#:property PublishAot=false
#:property RestorePackagesWithLockFile=false
#:property UseAppHost=false

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

if (args is not [var depsFile, var packageDirectory, var fallbackDirectory, var outputDirectory])
{
    Console.Error.WriteLine("Usage: collect-dotnet-notices <publish.deps.json> <NuGet package directory> <fallback directory> <output directory>");
    return 1;
}

try
{
    using var deps = JsonDocument.Parse(File.ReadAllText(depsFile));
    using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Join(fallbackDirectory, "manifest.json")));
    var fallbacks = manifest.RootElement.EnumerateArray()
        .SelectMany(group => group.GetProperty("packages").EnumerateArray()
            .Select(package => (Package: package.GetString()!, Rule: group)))
        .ToDictionary(entry => entry.Package, entry => entry.Rule, StringComparer.OrdinalIgnoreCase);
    using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(30),
        MaxResponseContentBufferSize = 1024 * 1024
    };
    var sourceCache = new Dictionary<string, byte[]>(StringComparer.Ordinal);
    var target = deps.RootElement.GetProperty("runtimeTarget").GetProperty("name").GetString()!;
    var libraries = deps.RootElement.GetProperty("libraries");
    var index = new List<string> { "ShutterSpool bundled .NET dependencies", "" };
    var documents = new Dictionary<string, byte[]>(StringComparer.Ordinal);

    foreach (var library in deps.RootElement.GetProperty("targets").GetProperty(target).EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
    {
        if (libraries.GetProperty(library.Name).GetProperty("type").GetString() != "package" || !HasRuntimeAssets(library.Value))
        {
            continue;
        }

        try
        {
            var identity = library.Name.ToLowerInvariant().Split('/');
            if (identity.Length != 2 || !identity.All(IsSafeName))
            {
                throw new InvalidDataException("Invalid package identity.");
            }

            var archivePath = Path.Join(packageDirectory, identity[0], identity[1], $"{identity[0]}.{identity[1]}.nupkg");
            using var archive = ZipFile.OpenRead(archivePath);
            var nuspec = archive.Entries.Single(entry => entry.FullName.Equals($"{identity[0]}.nuspec", StringComparison.OrdinalIgnoreCase));
            using var nuspecStream = nuspec.Open();
            var specification = XDocument.Load(nuspecStream);
            var ns = specification.Root!.Name.Namespace;
            var metadata = specification.Root.Element(ns + "metadata")!;
            var license = metadata.Element(ns + "license");
            var declaredLicense = (string?)license?.Attribute("type") == "file" ? license.Value : null;
            var declaredFile = declaredLicense is null ? null : archive.GetEntry(declaredLicense);
            if (declaredLicense is not null && declaredFile is null)
            {
                throw new InvalidDataException($"Declared license file '{declaredLicense}' is missing from the NuGet archive.");
            }

            index.Add(library.Name);
            if (metadata.Element(ns + "copyright") is { Value: var copyright } && !string.IsNullOrWhiteSpace(copyright))
            {
                index.Add($"  {copyright}");
            }

            var hasLicense = false;
            foreach (var entry in archive.Entries.OrderBy(entry => entry.FullName, StringComparer.Ordinal))
            {
                var isLicense = entry == declaredFile || IsLicenseFile(entry.Name);
                if (!isLicense && !Regex.IsMatch(entry.Name, @"^(?:third[ ._-]*party[ ._-]*)?(?:notices?|copyrights?|licenses?)[-_ .]?(?:[a-z0-9]+[.])?(?:txt|md|html?)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                {
                    continue;
                }

                using var stream = entry.Open();
                using var contents = new MemoryStream();
                stream.CopyTo(contents);
                RecordDocument(entry.Name, contents.ToArray(), $"NuGet {library.Name}:{entry.FullName}");
                hasLicense |= isLicense;
            }

            if (fallbacks.TryGetValue(library.Name, out var rule) || fallbacks.TryGetValue(identity[0], out rule))
            {
                foreach (var file in rule.GetProperty("documents").EnumerateArray())
                {
                    var name = file.GetProperty("file").GetString()!;
                    if (!IsSafeName(name))
                    {
                        throw new InvalidDataException($"Invalid upstream license or notice name '{name}'.");
                    }

                    var reviewed = File.ReadAllBytes(Path.Join(fallbackDirectory, name));
                    var source = file.GetProperty("source").GetString()!;
                    if (rule.TryGetProperty("repository", out var repository))
                    {
                        // A version-independent rule approves reviewed text, not an arbitrary new license.
                        // Only the commit ID comes from the package; the repository and paths are maintained here.
                        var repositoryName = repository.GetString()!;
                        var expectedUrl = $"https://github.com/{repositoryName}";
                        var provenance = metadata.Element(ns + "repository");
                        var commit = (string?)provenance?.Attribute("commit") ?? "";
                        var url = ((string?)provenance?.Attribute("url") ?? "").TrimEnd('/');
                        if (url.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                            url = url[..^4];
                        if (!Regex.IsMatch(repositoryName, @"^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$")
                            || !string.Equals(url, expectedUrl, StringComparison.OrdinalIgnoreCase)
                            || (string?)provenance?.Attribute("type") != "git"
                            || !Regex.IsMatch(commit, @"^[0-9a-fA-F]{40}$")
                            || (string?)license?.Attribute("type") != "expression"
                            || license?.Value != rule.GetProperty("licenseExpression").GetString())
                        {
                            throw new InvalidDataException("The license expression or repository provenance changed; review the upstream license and notices.");
                        }

                        var prefix = $"{expectedUrl}/blob/";
                        if (!source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Invalid reviewed upstream source URL.");
                        var pinned = source[prefix.Length..].Split('/', 2);
                        if (pinned.Length != 2 || !Regex.IsMatch(pinned[0], @"^[0-9a-fA-F]{40}$")
                            || pinned[1].Split('/').Any(segment => !IsSafeName(segment) || segment is "." or ".."))
                            throw new InvalidDataException("Invalid reviewed upstream source revision or path.");

                        // A previously reviewed commit is already pinned; otherwise retrieve the precise
                        // package's source document and fail closed if any reviewed bytes changed.
                        if (!string.Equals(commit, pinned[0], StringComparison.OrdinalIgnoreCase))
                        {
                            var raw = $"https://raw.githubusercontent.com/{repositoryName}/{commit}/{pinned[1]}";
                            if (!sourceCache.TryGetValue(raw, out var current))
                            {
                                current = await http.GetByteArrayAsync(raw);
                                sourceCache.Add(raw, current);
                            }
                            if (!reviewed.AsSpan().SequenceEqual(current))
                                throw new InvalidDataException($"Upstream license or notice '{name}' changed; review the new text.");
                        }
                        source = $"{prefix}{commit}/{pinned[1]}";
                    }
                    else if (!rule.GetProperty("packages").EnumerateArray().Any(package =>
                                 string.Equals(package.GetString(), library.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        throw new InvalidDataException("A version-independent fallback needs a repository and license expression.");
                    }

                    RecordDocument(name, reviewed, source);
                    hasLicense |= file.GetProperty("license").GetBoolean();
                }
            }

            if (!hasLicense)
            {
                throw new InvalidDataException("No license text was found. Add the upstream license and applicable notice files to tools/dotnet-notices/manifest.json.");
            }

            index.Add("");
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            throw new InvalidDataException($"{library.Name}: {exception.Message}", exception);
        }
    }

    if (documents.Count == 0)
    {
        throw new InvalidDataException($"No bundled NuGet packages found in '{depsFile}'.");
    }

    Directory.CreateDirectory(Path.Join(outputDirectory, "documents"));
    foreach (var (path, contents) in documents)
    {
        File.WriteAllBytes(Path.Join(outputDirectory, path), contents);
    }

    File.WriteAllText(Path.Join(outputDirectory, "INDEX.txt"), string.Join('\n', index));
    return 0;

    void RecordDocument(string name, byte[] contents, string source)
    {
        using var reader = new StreamReader(new MemoryStream(contents));
        var text = reader.ReadToEnd();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(source) ||
            !text.Any(character => !char.IsWhiteSpace(character) && !char.IsControl(character) && character != '\uFEFF'))
        {
            throw new InvalidDataException($"Invalid license or notice document '{name}'.");
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(contents));
        var safeName = Regex.Replace(name, @"[^A-Za-z0-9._+-]+", "-").TrimEnd('.');
        var path = $"documents/{hash}-{safeName}";
        documents.TryAdd(path, contents);
        index.Add($"  {path} ({source})");
    }
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

static bool HasRuntimeAssets(JsonElement package)
    => package.EnumerateObject().Any(kind => kind.Name is "runtime" or "native" or "resources" or "runtimeTargets"
        && kind.Value.EnumerateObject().Any(asset => Path.GetFileName(asset.Name) != "_._"));

static bool IsSafeName(string name)
    => Regex.IsMatch(name, @"^[A-Za-z0-9][A-Za-z0-9._+-]*$");

static bool IsLicenseFile(string name)
    => Regex.IsMatch(name, @"^(?:licen[sc]e|copying)(?:\.(?:txt|md|html?))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
