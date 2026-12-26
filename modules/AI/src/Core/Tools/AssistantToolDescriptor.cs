namespace Elsa.AI.Core.Tools;

/// <summary>An installed module's trusted tool contract, including its supported execution location.</summary>
public sealed record AssistantToolDescriptor(
    string Name,
    string DisplayName,
    string Description,
    AssistantToolMutability Mutability,
    AssistantRisk Risk,
    string JsonSchema,
    IReadOnlyCollection<string> RequiredPermissions,
    IReadOnlyCollection<string> AssistantScopes)
{
    public string ModuleId { get; init; } = string.Empty;
    public string ContractVersion { get; init; } = "1";
    /// <summary>Installed context source owning disclosure of this tool's results. Missing support fails closed before provider use.</summary>
    public string? DisclosureSourceId { get; init; }
    public AssistantExecutionLocation ExecutionLocation { get; init; } = AssistantExecutionLocation.Server;
    public string? ResultType { get; init; }
    public string? ResultSchemaVersion { get; init; }
    public string? ResultJsonSchema { get; init; }
    public string? ResultRendererId { get; init; }
}

/// <summary>Whether a tool only reads state or mutates it. Mutating tools are policy-gated.</summary>
public enum AssistantToolMutability
{
    ReadOnly,
    Mutating
}

public enum AssistantExecutionLocation
{
    Server,
    ClientWorkingState
}

public enum AssistantEffectScope
{
    ClientWorkingState,
    ServerPersisted
}
