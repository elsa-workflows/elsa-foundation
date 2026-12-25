using System.Collections.ObjectModel;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>One visible variable a script's computed read can reach: its author-facing name, declaring scope, key and committed envelope.</summary>
public sealed record RuntimeReadableVariable
{
    public RuntimeReadableVariable(string name, string scopeId, string variableKey, ValueEnvelope envelope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(variableKey);
        ArgumentNullException.ThrowIfNull(envelope);
        Name = name;
        ScopeId = scopeId;
        VariableKey = variableKey;
        Envelope = envelope;
    }

    public string Name { get; }
    public string ScopeId { get; }
    public string VariableKey { get; }
    public ValueEnvelope Envelope { get; }
}
