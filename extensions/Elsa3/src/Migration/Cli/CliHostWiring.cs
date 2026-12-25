using Elsa.Migration.Host;
using Elsa3.Migration.Tooling;

namespace Elsa3.Migration.Cli;

/// <summary>
/// The CLI's way to the migration host (spec 1237 research R-5): the host assembly, the settings files that ship beside
/// this assembly, and the host's two wiring methods (T004a) as delegates.
/// </summary>
internal static class CliHostWiring
{
    public static HostWiring Create()
    {
        var hostAssembly = typeof(MigrationHost).Assembly;
        return new HostWiring(
            hostAssembly,
            AppContext.BaseDirectory,
            // The CLI passes no command-line arguments to the host's configuration (FR-008).
            (builder, folder, environment, includeLocalSources) =>
                MigrationHost.AddHostConfiguration(builder, folder, environment, hostAssembly, [], includeLocalSources),
            MigrationHost.AddHostServices);
    }
}
