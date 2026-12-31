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
    /// Whether the configuration has every setting that the files on disk have. Settings are missing after the watcher met a file
    /// that it couldn't read, which empties the settings of that file.
    /// </summary>
    /// <remarks>Values aren't compared: an older value is still a valid one, and an application may have set another in code.</remarks>
    /// <inheritdoc cref="Load" path="/exception"/>
    public bool AreLoaded() => configuration is not IConfigurationRoot root || root.Providers.OfType<FileConfigurationProvider>().All(IsLoaded);

    private static bool IsLoaded(FileConfigurationProvider loaded)
    {
        // Disposed on its own, because the root's constructor reads the file and can throw.
        using var provider = (FileConfigurationProvider)loaded.Source.Build(new ConfigurationBuilder());
        using var onDisk = new ConfigurationRoot([provider]);
        return onDisk.AsEnumerable().All(setting => setting.Value is null || loaded.TryGet(setting.Key, out _));
    }
}
