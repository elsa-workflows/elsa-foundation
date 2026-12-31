namespace Elsa.AI.Core.Capabilities;

public sealed record AssistantCapability(
    string Id,
    string? ModuleId,
    string DisplayName,
    string Description,
    AssistantCapabilityKind Kind,
    AssistantRisk Risk,
    IReadOnlyCollection<string> Surfaces,
    IReadOnlyCollection<string> RequiredPermissions,
    IReadOnlyCollection<string> ContextKinds)
{
    public IReadOnlyCollection<string> Modes { get; init; } = [];
}

public enum AssistantCapabilityKind
{
    Answer,
    Context,
    PromptStarter,
    Proposal,
    Action
}
