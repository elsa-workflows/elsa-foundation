using Elsa.Secrets.Core;

namespace Elsa.Connections.Management.Update;

/// <summary>A new value for an owned secret the stored document already resolves, written only after the save wins.</summary>
internal sealed record ReplacementValue(string FieldName, string SecretName, string Value, SecretMetadata? Current);
