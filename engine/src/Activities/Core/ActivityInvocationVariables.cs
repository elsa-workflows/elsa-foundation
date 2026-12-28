using System.Text.Json;

namespace Elsa.Activities;

/// <summary>Visible workflow variables for one declared inline invocation.</summary>
/// <remarks>Reads honor the published lexical scope. Successful writes are staged until the activity completes.</remarks>
public interface IActivityVariables
{
    /// <summary>The visible names, nearest scope first, with each name listed once.</summary>
    IReadOnlyList<string> Names { get; }

    /// <summary>Reads a JSON copy, including pending writes from this invocation.</summary>
    ActivityVariableRead Read(string name);

    /// <summary>Whether the named variable is visible but cannot be written.</summary>
    bool IsReadOnly(string name);

    /// <summary>Stages a replacement for the named variable. A refusal faults the invocation even if caught.</summary>
    void Write(string name, JsonElement value);
}

/// <summary>A read's value, a missing name, or a value-free refusal.</summary>
public readonly record struct ActivityVariableRead(bool Found, JsonElement Value, string? Refusal = null);

/// <summary>Read-only execution policies of the workflow owning the current invocation.</summary>
public interface IActivityExecutionSettings
{
    /// <summary>Whether the workflow represents an undefined value as JSON null.</summary>
    bool UndefinedAsNull { get; }
}
