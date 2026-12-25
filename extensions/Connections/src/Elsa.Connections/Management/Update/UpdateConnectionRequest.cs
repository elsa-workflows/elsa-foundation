using Elsa.Connections.Core.Management;

namespace Elsa.Connections.Management.Update;

internal sealed class UpdateConnectionRequest
{
    public string Name { get; set; } = "";
    public string? DisplayName { get; set; }
    public IDictionary<string, string>? Settings { get; set; }
    public IDictionary<string, ConnectionSecretFieldInput>? SecretFields { get; set; }

    /// <summary>
    /// Null keeps the stored tags. Not an <c>ICollection</c>, a list or an array: the binder turns one of those that the
    /// body leaves out into an empty one, which would erase the tags.
    /// </summary>
    public IReadOnlyCollection<string>? Tags { get; set; }
}
