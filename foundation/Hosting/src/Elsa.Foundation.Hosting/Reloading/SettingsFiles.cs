using Microsoft.Extensions.Configuration;

namespace Elsa.Foundation.Hosting.Reloading;

/// <summary>The files that the host reads its settings from.</summary>
internal sealed class SettingsFiles(IConfiguration configuration)
{
    /// <summary>Reads the files into the host's configuration. The file watcher reports an edit late, and on some mounted volumes never.</summary>
    /// <exception cref="InvalidDataException">A file is not valid, for example because it is only half written.</exception>
    /// <exception cref="IOException">A file can't be read, or a required one is missing.</exception>
    /// <exception cref="UnauthorizedAccessException">The host may not read a file.</exception>
    public void Load() => (configuration as IConfigurationRoot)?.Reload();

    /// <summary>
    /// Whether the configuration holds everything that the files on disk set. It doesn't after an edit that was not loaded yet, nor
    /// when the watcher met a file that it couldn't read, which empties the settings of that file.
    /// </summary>
    /// <inheritdoc cref="Load" path="/exception"/>
    public bool AreLoaded() => configuration is not IConfigurationRoot root || root.Providers.OfType<FileConfigurationProvider>().All(IsLoaded);

    private static bool IsLoaded(FileConfigurationProvider loaded)
    {
        using var onDisk = new ConfigurationRoot([loaded.Source.Build(new ConfigurationBuilder())]);
        return onDisk.AsEnumerable().All(setting => setting.Value is null || (loaded.TryGet(setting.Key, out var value) && value == setting.Value));
    }
}
