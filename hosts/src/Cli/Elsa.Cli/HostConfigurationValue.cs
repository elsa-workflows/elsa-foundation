using Elsa.Cli.Worker;
using Microsoft.Extensions.Configuration;

namespace Elsa.Cli;

/// <summary>
/// One key out of the host's own settings files (<see cref="HostSettingsFiles"/>). Only those files are read, and only the one key
/// is lifted out of them, so a scalar setting is all that can cross: a host that sets it through its process environment is
/// invisible here.
/// </summary>
internal static class HostConfigurationValue
{
    /// <summary>The value of <paramref name="key"/>, or <see langword="null"/> when the host sets none.</summary>
    /// <param name="hint">What the operator can do instead, appended to the refusal for files that cannot be read.</param>
    public static string? Read(string hostDirectory, string environment, string key, string hint = "")
    {
        try
        {
            var builder = new ConfigurationBuilder();
            foreach (var file in HostSettingsFiles.All(hostDirectory, environment))
                builder.AddJsonFile(file, optional: true, reloadOnChange: false);
            return builder.Build()[key];
        }
        catch (Exception failure) when (failure is FormatException or InvalidDataException or IOException)
        {
            throw CliRefusal.Resolution(
                "host-configuration-unreadable",
                $"The host's settings files beside '{hostDirectory}' could not be read for '{key}': {failure.Message}{hint}");
        }
    }
}
