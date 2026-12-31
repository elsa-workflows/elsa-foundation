namespace Elsa.Cli.Worker;

/// <summary>
/// The JSON files a host layers at startup, in the order it layers them. Every reader in this tool takes its files from here,
/// so none of them can judge a host by a file that host doesn't read.
/// </summary>
/// <remarks>
/// A host image with baked packages reads the shells file of its profile. The one beside such a host belongs to the base image
/// and is never read.
/// </remarks>
public static class HostSettingsFiles
{
    /// <summary>The shells file, its <paramref name="environment"/> overlay, and the file that a deployment mounts, which wins.</summary>
    public static IReadOnlyList<string> Shells(string hostDirectory, string environment) =>
    [
        ImageBuilderProfile.Open(hostDirectory)?.ShellSettingsPath ?? Path.Join(hostDirectory, "shells.json"),
        Path.Join(hostDirectory, $"shells.{environment}.json"),
        Path.Join(hostDirectory, "settings", "shells.json")
    ];

    /// <summary>The appsettings files, then the shells files, which win.</summary>
    public static IReadOnlyList<string> All(string hostDirectory, string environment) =>
    [
        Path.Join(hostDirectory, "appsettings.json"),
        Path.Join(hostDirectory, $"appsettings.{environment}.json"),
        .. Shells(hostDirectory, environment)
    ];
}
