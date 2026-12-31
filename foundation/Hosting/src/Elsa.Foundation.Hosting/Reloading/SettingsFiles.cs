using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace Elsa.Foundation.Hosting.Reloading;

/// <summary>What the settings files hold, compared with the configuration in memory.</summary>
/// <param name="Version">A hash of what the files set. A change of layout or comments alone is no new version.</param>
/// <param name="IsLoaded">Whether the configuration in memory has these settings, and none that the files had before.</param>
/// <param name="IsMissing">Whether the configuration in memory lacks a setting that the files have.</param>
internal sealed record SettingsOnDisk(string Version, bool IsLoaded, bool IsMissing);

/// <summary>The files that the host reads its settings from.</summary>
internal sealed class SettingsFiles(IConfiguration configuration) : IDisposable
{
    private readonly object _gate = new();
    private readonly HashSet<(int File, string Key)> _known = new(new FileKeyComparer());
    private (FileConfigurationProvider InMemory, FileConfigurationProvider OnDisk)[]? _files;

    /// <summary>Whether this error of a member says that a file is missing, not accessible or not valid, for example because it is only half written.</summary>
    public static bool IsUnreadable(Exception error) => error is InvalidDataException or IOException or UnauthorizedAccessException;

    /// <summary>Reads the files into the host's configuration. The file watcher reports an edit late, and on some mounted volumes never.</summary>
    public void Load() => (configuration as IConfigurationRoot)?.Reload();

    /// <summary>Reads the files, and leaves the configuration in memory as it is.</summary>
    /// <remarks>
    /// A setting in memory that no file ever had doesn't count as a difference, because setting a value in code writes it to the
    /// provider of every file too.
    /// </remarks>
    public SettingsOnDisk Read()
    {
        lock (_gate)
        {
            // Kept for the life of the host, because each new provider starts watching its file and a polling watcher never lets go.
            _files ??= [.. ((configuration as IConfigurationRoot)?.Providers ?? []).OfType<FileConfigurationProvider>()
                .Select(file => (file, (FileConfigurationProvider)file.Source.Build(new ConfigurationBuilder())))];

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var (stale, missing) = (false, false);
            for (var index = 0; index < _files.Length; index++)
            {
                var (inMemory, onDisk) = _files[index];
                onDisk.Load();
                foreach (var (key, value) in Settings(onDisk))
                {
                    hash.AppendData(Encoding.UTF8.GetBytes($"{key}\0{value}\0"));
                    _known.Add((index, key));
                    var found = inMemory.TryGet(key, out var used);
                    missing |= !found && value is not null;
                    stale |= found && used != value;
                }

                hash.AppendData([0]);
                stale |= Settings(inMemory).Any(setting => _known.Contains((index, setting.Key)) && !onDisk.TryGet(setting.Key, out _));
            }

            return new(Convert.ToHexStringLower(hash.GetHashAndReset())[..12], !stale && !missing, missing);
        }
    }

    public void Dispose()
    {
        foreach (var (_, onDisk) in _files ?? [])
            onDisk.Dispose();
    }

    private static IEnumerable<(string Key, string? Value)> Settings(IConfigurationProvider file, string? parent = null)
    {
        foreach (var name in file.GetChildKeys([], parent).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var key = parent is null ? name : ConfigurationPath.Combine(parent, name);
            if (file.TryGet(key, out var value))
                yield return (key, value);
            foreach (var setting in Settings(file, key))
                yield return setting;
        }
    }

    private sealed class FileKeyComparer : IEqualityComparer<(int File, string Key)>
    {
        public bool Equals((int File, string Key) x, (int File, string Key) y) => x.File == y.File && StringComparer.OrdinalIgnoreCase.Equals(x.Key, y.Key);
        public int GetHashCode((int File, string Key) key) => HashCode.Combine(key.File, StringComparer.OrdinalIgnoreCase.GetHashCode(key.Key));
    }
}
