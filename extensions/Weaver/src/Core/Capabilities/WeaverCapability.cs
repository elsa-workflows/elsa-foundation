namespace Elsa.Weaver.Core.Capabilities;

public sealed record WeaverCapability(
    string Id,
    string? ModuleId,
    string DisplayName,
    string Description,
    WeaverCapabilityKind Kind,
    WeaverRisk Risk,
    IReadOnlyCollection<string> Surfaces,
    IReadOnlyCollection<string> RequiredPermissions,
    IReadOnlyCollection<string> ContextKinds)
{
    public IReadOnlyCollection<string> Modes { get; init; } = [];
}

public enum WeaverCapabilityKind
{
    Answer,
    Context,
    PromptStarter,
    Proposal,
    Action
}
