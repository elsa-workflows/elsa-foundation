using System.Text.Json;

namespace Elsa.Serialization.Core;

/// <summary>
/// The JSON hash of one contract type, with the type's serialization metadata built once.
/// <see cref="JsonHashInput.Hash{T}(T)"/> builds that metadata for every call, so that it never keeps a type of an
/// unloadable assembly alive. Code that hashes the same type often keeps one of these in a static field instead: the
/// metadata then lives as long as the code that owns the type. Both give the same hash.
/// </summary>
public sealed class JsonHashContract<T>
{
    private readonly JsonSerializerOptions _options;

    internal JsonHashContract(JsonSerializerOptions options) => _options = options;

    /// <summary>Serializes the value with the fixed hash settings, then hashes its canonical form.</summary>
    public string Hash(T value) => JsonHashInput.Hash(JsonSerializer.SerializeToElement(value, _options));
}
