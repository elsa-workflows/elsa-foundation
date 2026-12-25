using System.Reflection;
using Elsa3.Mapping.Conversion;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Elsa3.Migration.Tooling;

/// <summary>The two commands (spec 1237 FR-001).</summary>
internal enum MigrationCommand
{
    /// <summary>The migration host's committed composition plus the Elsa 3 addition list.</summary>
    Inventory,

    /// <summary>As <see cref="Inventory"/>, plus the host's local configuration sources.</summary>
    Assess
}

/// <summary>
/// How the CLI reaches the migration host without the tooling referencing it (spec 1237 research R-5, T008): the host
/// assembly, the folder with the settings files, and the host's two wiring methods (T004a) as delegates. Tests pass their
/// own through the internal seam.
/// </summary>
/// <param name="SettingsFolder">Holds the host's settings files and the Elsa 3 addition list.</param>
/// <param name="AddConfiguration">
/// <c>MigrationHost.AddHostConfiguration</c> bound to the host assembly and an empty argument list:
/// (builder, settings folder, environment, include local sources).
/// </param>
/// <param name="AddServices"><c>MigrationHost.AddHostServices</c>.</param>
internal sealed record HostWiring(
    Assembly HostAssembly,
    string SettingsFolder,
    Action<IConfigurationBuilder, string, string, bool> AddConfiguration,
    Action<IHostApplicationBuilder> AddServices);

/// <summary>One run of the migration CLI, as the command line gave it.</summary>
/// <param name="OutputPath">The output folder as it was given; the CLI prints it back unchanged (FR-005).</param>
/// <param name="SourceTimeZone">
/// The Elsa 3 server's IANA time zone from <c>--source-time-zone</c>, or null. When set, the run's converter reads Elsa 3
/// local date and time in that zone (date interpretation <c>SourceTimeZone</c>); the setting reaches the CLI's own
/// <c>Elsa3Mapping</c> feature only, never the migration host's configuration.
/// </param>
/// <param name="SourceHttpTimeout">
/// The time-out of the Elsa 3 server's HTTP client from <c>--source-http-timeout</c>, or null: then a workflow that sends
/// HTTP requests is refused. It reaches the converter as <paramref name="SourceTimeZone"/> does.
/// </param>
internal sealed record MigrationRequest(
    MigrationCommand Command,
    string ExportPath,
    string OutputPath,
    bool AllVersions,
    string ToolVersion,
    string? SourceTimeZone = null,
    TimeSpan? SourceHttpTimeout = null)
{
    /// <summary>
    /// From <c>--also-as-workflow</c>: the definition ids of the reusable workflows that callers also start by that id. Each
    /// one migrates to its activity and to a workflow of the same id that runs the activity.
    /// </summary>
    public IReadOnlyList<string> AlsoAsWorkflow { get; init; } = [];

    /// <summary>The output folder when <c>--out</c> is not given (contracts/cli.md).</summary>
    public const string DefaultOutputPath = "elsa3-migration-out";

    /// <summary>The report's <c>command</c> value.</summary>
    public string CommandName => Command == MigrationCommand.Assess ? "assess" : "inventory";

    /// <summary>
    /// Checks the arguments that need no file system beyond the paths themselves; returns the <c>arguments</c> refusal,
    /// or null. Whether the export exists, is a folder or a zip, and holds a definition is the export reader's to decide.
    /// </summary>
    public MigrationRefusal? Validate()
    {
        if (!Enum.IsDefined(Command))
            return new(MigrationRefusal.Arguments, "The command must be 'workflows inventory' or 'workflows assess'.");
        if (string.IsNullOrWhiteSpace(ExportPath))
            return new(MigrationRefusal.Arguments, "No export was given; pass the folder or the .zip file that holds the Elsa 3 export, as in 'workflows inventory ./acme-export'.");
        if (string.IsNullOrWhiteSpace(OutputPath))
            return new(MigrationRefusal.Arguments, "--out was given without a folder; pass a folder such as '--out ./acme-migration', or leave --out off to use the default folder.");
        if (string.IsNullOrWhiteSpace(ToolVersion))
            return new(MigrationRefusal.Arguments, "The tool version is missing.");
        if (ExportPath.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return new(MigrationRefusal.Arguments, "The export path holds a character that a path cannot have; pass the folder or the .zip file that holds the Elsa 3 export.");
        if (OutputPath.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return new(MigrationRefusal.Arguments, "The --out folder holds a character that a path cannot have; pass a folder such as '--out ./acme-migration'.");
        if (SourceTimeZone is not null
            && (string.IsNullOrWhiteSpace(SourceTimeZone) || !TimeZoneInfo.TryFindSystemTimeZoneById(SourceTimeZone, out var zone) || !zone.HasIanaId))
            return new(MigrationRefusal.Arguments, $"--source-time-zone '{SourceTimeZone}' is not an IANA time zone ID this machine knows; use one such as 'Europe/Amsterdam'.");
        if (SourceHttpTimeout is { } timeout && !Elsa3ConversionOptions.IsSupportedHttpTimeout(timeout))
            return new(MigrationRefusal.Arguments, $"--source-http-timeout '{timeout}' is not above zero and at most one day; write hours, minutes and seconds, such as '00:01:40' for 100 seconds.");
        // An existing file, the export zip included, cannot be the output folder.
        if (File.Exists(OutputPath))
            return new(MigrationRefusal.Arguments, "The --out path names a file; it must be a folder.");
        for (var parent = Path.GetDirectoryName(Path.GetFullPath(OutputPath)); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
        {
            if (File.Exists(parent))
                return new(MigrationRefusal.Arguments, "The --out path lies inside a file; it must be a folder.");
        }

        // The run replaces these entries of --out; an export that is one of them, or lies inside one, would be deleted.
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var export = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ExportPath));
        var output = Path.GetFullPath(OutputPath);
        foreach (var replaced in new[] { OutputSwap.MigratedName, OutputSwap.ReportJsonName, OutputSwap.ReportHtmlName })
        {
            var entry = Path.TrimEndingDirectorySeparator(Path.Combine(output, replaced));
            if (string.Equals(export, entry, comparison) || export.StartsWith(entry + Path.DirectorySeparatorChar, comparison))
                return new(MigrationRefusal.Arguments, $"The export lies in --out's '{replaced}', which the run replaces; choose another --out.");
        }

        return null;
    }
}
