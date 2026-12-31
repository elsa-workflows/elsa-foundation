using Microsoft.Extensions.Configuration;
using System.Runtime.CompilerServices;

namespace Elsa.Cli.Worker;

/// <summary>
/// The host's own settings files, layered the way the host itself layers them: the configuration root <c>--restore</c>
/// hands to Nuplane.
/// </summary>
/// <remarks>
/// <para>
/// Nothing else is layered — no environment variables and no command line — because both would be facts about this
/// process rather than about the host being restored for, exactly as <c>--environment</c> is read from the
/// flag and never from this process's own <c>ASPNETCORE_ENVIRONMENT</c>.
/// </para>
/// <para>
/// This is read in the <em>worker</em>, not the front end, and that placement is the point: a feed's
/// <c>Credentials</c> value lives in these files, so it must never be lifted into the request that crosses
/// the process boundary. The worker reads the files itself and hands the root straight to Nuplane.
/// </para>
/// <para>
/// <see cref="Read"/> is the only method here that names a configuration type. The worker ships no
/// <c>Microsoft.Extensions.Configuration.*</c> of its own — the host's closure supplies them, the same way
/// it supplies Nuplane — so it is <see cref="MethodImplOptions.NoInlining"/> and is called only once a
/// caller has decided this host is one that carries them.
/// </para>
/// </remarks>
internal static class HostConfiguration
{
    /// <summary>Whether the host has any settings file. Names no configuration type, so any caller may ask.</summary>
    public static bool Exists(string hostDirectory, string environment) =>
        HostSettingsFiles.All(hostDirectory, environment).Any(File.Exists);

    /// <summary>
    /// The host's configuration root — the one that nests Nuplane's keys under a <c>Nuplane</c> section.
    /// The root is handed on as-is: Nuplane resolves that section itself and passes the resolved section to
    /// a module registration callback, so nothing here has to know where Nuplane's own keys begin.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static IConfiguration Read(string hostDirectory, string environment)
    {
        var builder = new ConfigurationBuilder();
        foreach (var file in HostSettingsFiles.All(hostDirectory, environment))
            builder.AddJsonFile(file, optional: true, reloadOnChange: false);

        var configuration = builder.Build();
        return ImageBuilderProfile.Open(hostDirectory)?.Configure(configuration) ?? configuration;
    }
}
