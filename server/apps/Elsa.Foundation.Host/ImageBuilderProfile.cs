using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

internal sealed class ImageBuilderProfile(string directory, string contentRoot)
{
    private const string FeedName = "baked";
    private const string Feeds = "Nuplane:Setup:Feeds";
    private const string Manifest = "profile-desired.json";
    private const string Lock = "nuplane.lock.json";

    public string ShellSettingsPath => Path.Combine(directory, "shells.json");

    public static ImageBuilderProfile? Open(string contentRoot)
    {
        var directory = Path.Combine(contentRoot, "profile");
        return File.Exists(Path.Combine(directory, Manifest)) ? new ImageBuilderProfile(directory, contentRoot) : null;
    }

    public IConfiguration Configure(ConfigurationManager configuration)
    {
        var feed = Path.Combine(directory, "packages");
        var lockPath = Path.Combine(directory, Lock);
        StageActivities(feed, lockPath);

        configuration["ConnectionStrings:Elsa"] ??= $"Data Source={Path.Combine(contentRoot, "data", "elsa.db")}";
        // Build a replacement feed list so the default remote feeds cannot participate in a baked profile.
        var original = configuration.AsEnumerable().Where(entry =>
            !entry.Key.Equals(Feeds, StringComparison.OrdinalIgnoreCase) &&
            !entry.Key.StartsWith(Feeds + ":", StringComparison.OrdinalIgnoreCase));
        return new ConfigurationBuilder()
            .AddInMemoryCollection(original)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{Feeds}:0:Name"] = FeedName,
                [$"{Feeds}:0:DirectoryPath"] = feed,
                [$"{Feeds}:0:Directory:Role"] = "Cache",
                [$"{Feeds}:0:Directory:Watch"] = "false",
                ["Nuplane:Convergence:Manifest:Enabled"] = "true",
                ["Nuplane:Convergence:Manifest:Path"] = Path.Combine(directory, Manifest),
                ["Nuplane:FeedResolution:OfflineMode"] = "true",
                ["Nuplane:LockFile:Mode"] = "Strict",
                ["Nuplane:LockFile:Path"] = lockPath,
                ["Nuplane:LockFile:FailOnHashMismatch"] = "true",
                ["Nuplane:Reconciliation:StartupFailurePolicy"] = "FailHost",
                ["Nuplane:Loading:DefaultLoadMode"] = "HostIntegrated",
            }).Build();
    }

    private void StageActivities(string feed, string lockPath)
    {
        using var profileLock = JsonDocument.Parse(File.ReadAllBytes(lockPath));
        var destination = Directory.CreateDirectory(Path.Combine(contentRoot, "profile-activities"));
        var staged = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in profileLock.RootElement.GetProperty("packages").EnumerateArray())
        {
            var id = package.GetProperty("id").GetString()!;
            if (!id.StartsWith("Elsa.", StringComparison.OrdinalIgnoreCase))
                continue;

            var version = package.GetProperty("version").GetString();
            var file = $"{id}.{version}.nupkg".ToLowerInvariant();
            if (file != Path.GetFileName(file))
                throw new InvalidDataException("Invalid archive name in the baked Nuplane lock.");

            using var stream = File.OpenRead(Path.Combine(feed, file));
            var hash = "sha512:" + Convert.ToBase64String(SHA512.HashData(stream));
            if (hash != package.GetProperty("hash").GetString())
                throw new InvalidDataException($"The archive for {id} {version} differs from the baked Nuplane lock.");

            stream.Position = 0;
            using var archive = new ZipArchive(stream);
            foreach (var asset in archive.Entries)
            {
                // Lean Essentials' Elsa assemblies target .NET 10. The CLR scanner consumes a flat folder.
                if (!asset.FullName.Equals($"lib/net10.0/{asset.Name}", StringComparison.OrdinalIgnoreCase) ||
                    !asset.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    continue;

                using var source = asset.Open();
                var fingerprint = SHA256.HashData(source);
                if (staged.TryGetValue(asset.Name, out var existing))
                {
                    if (!existing.AsSpan().SequenceEqual(fingerprint))
                        throw new InvalidDataException($"Two baked packages supply different copies of {asset.Name}.");
                    continue;
                }

                asset.ExtractToFile(Path.Combine(destination.FullName, asset.Name), overwrite: true);
                staged.Add(asset.Name, fingerprint);
            }
        }
    }
}
