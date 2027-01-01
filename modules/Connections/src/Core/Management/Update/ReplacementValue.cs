using Elsa.Secrets.Core.Management;

namespace Elsa.Connections.Core.Management.Update;

/// <summary>A pending write for a field that the stored connection already resolves.</summary>
internal sealed class ReplacementValue(string fieldName, string value, ManagedSecretState? current)
{
    public string FieldName { get; } = fieldName;
    public string Value { get; } = value;
    public ManagedSecretState? Current { get; } = current;
}
