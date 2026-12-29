using Microsoft.Extensions.Configuration;

/// <summary>
/// The folder an image builder adds to this host's image: the packages, their lock and the shells file the host starts from.
/// The migration tool compiles this file too, so it prepares the database for the modules the image runs.
/// </summary>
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

    public IConfiguration Configure(IConfiguration configuration)
    {
        var feed = Path.Combine(directory, "packages");
        var lockPath = Path.Combine(directory, Lock);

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
}
