using System.Text.Json;

namespace Elsa.Serialization.Core;

/// <summary>
/// The JSON hash of one contract type, with the type's serialization metadata built once.
/// <see cref="JsonHashInput.Hash{T}(T)"/> builds that metadata for every call, so that it never keeps a type of an
/// unloadable assembly alive. Code that hashes the same type often keeps one of these instead. The metadata lives as
/// long as the contract, and it covers every type that a hashed value carries. So use a contract only for a type whose
/// members are all closed types: an <see cref="object"/> or polymorphic member can carry a type of an unloadable
/// assembly, and that needs <see cref="JsonHashInput.Hash{T}(T)"/>. Both give the same hash.
/// </summary>
public sealed class JsonHashContract<T>
{
    private readonly JsonSerializerOptions _options;

    internal JsonHashContract(JsonSerializerOptions options) => _options = options;

    /// <summary>Serializes the value with the fixed hash settings, then hashes its canonical form.</summary>
    public string Hash(T value) => JsonHashInput.Hash(JsonSerializer.SerializeToElement(value, _options));
}
