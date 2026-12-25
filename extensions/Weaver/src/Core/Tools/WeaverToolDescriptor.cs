namespace Elsa.Weaver.Core.Tools;

/// <summary>An installed module's trusted tool contract, including its supported execution location.</summary>
public sealed record WeaverToolDescriptor(
    string Name,
    string DisplayName,
    string Description,
    WeaverToolMutability Mutability,
    WeaverRisk Risk,
    string JsonSchema,
    IReadOnlyCollection<string> RequiredPermissions,
    IReadOnlyCollection<string> WeaverScopes)
{
    public string ModuleId { get; init; } = string.Empty;
    public string ContractVersion { get; init; } = "1";
    /// <summary>Installed context source owning disclosure of this tool's results. Missing support fails closed before provider use.</summary>
    public string? DisclosureSourceId { get; init; }
    public WeaverExecutionLocation ExecutionLocation { get; init; } = WeaverExecutionLocation.Server;
    public string? ResultType { get; init; }
    public string? ResultSchemaVersion { get; init; }
    public string? ResultJsonSchema { get; init; }
    public string? ResultRendererId { get; init; }
}

/// <summary>Whether a tool only reads state or mutates it. Mutating tools are policy-gated.</summary>
public enum WeaverToolMutability
{
    ReadOnly,
    Mutating
}

public enum WeaverExecutionLocation
{
    Server,
    ClientWorkingState
}

public enum WeaverEffectScope
{
    ClientWorkingState,
    ServerPersisted
}
