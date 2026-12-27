namespace Elsa.Workflows.Engine.Contracts;

/// <summary>The names of a finished workflow's outputs and the JSON values allowed in its record.
/// A null value means the body was omitted. The provider assigns the identity and capture time.</summary>
public sealed class WorkflowOutputProjection(string names, byte[]? value)
{
    public string Names { get; } = names;
    public byte[]? Value { get; } = value;
}
