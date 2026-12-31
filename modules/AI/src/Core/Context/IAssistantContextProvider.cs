using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Tools;

namespace Elsa.AI.Core.Context;

public interface IAssistantContextProvider
{
    AssistantContextProviderDescriptor Descriptor { get; }

    string ScopeKind => Descriptor.ScopeKind;

    ValueTask<AssistantContextContribution> CollectAsync(AssistantContextRequest request, CancellationToken cancellationToken = default);

    /// <summary>Re-admits this source's retained evidence under current native authority; no effects may be executed.</summary>
    /// <remarks>The default refuses disclosure. Success authorizes supplied historical evidence/results unchanged;
    /// the returned attachments may omit obsolete current context. Implementations must not downgrade authority failures to optional limitations.</remarks>
    ValueTask<AssistantContextContribution> AdmitDisclosureAsync(AssistantContextDisclosureRequest request, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(new AssistantContextContribution([], [new(Descriptor.Id, "assistant.context.disclosure_unavailable",
            "The installed context source cannot establish current disclosure authority. Start a fresh request after updating the module.", true)]));
}

/// <summary>Installed context source identity and the client schemas it can admit.</summary>
public sealed record AssistantContextProviderDescriptor(
    string Id,
    string ModuleId,
    string ScopeKind,
    IReadOnlyCollection<string> ContextKinds,
    IReadOnlyCollection<string> SchemaVersions,
    IReadOnlyCollection<string> ResourceTypes)
{
    /// <summary>Whether a missing, failed or timed-out source blocks provider use. Existing sources remain required by default.</summary>
    public bool Required { get; init; } = true;
}

public sealed record AssistantContextRequest(
    string SessionId,
    string ScopeKind,
    IReadOnlyDictionary<string, string> Inputs)
{
    public AssistantResourceTarget? Target { get; init; }
    public IReadOnlyCollection<AssistantContextAttachment> CallerAttachments { get; init; } = [];
    public AssistantClientBinding? Client { get; init; }
    /// <summary>Server-only retained evidence admission; caller attachments cannot select this phase.</summary>
    public AssistantContextDisclosureRequest? Disclosure { get; init; }
}

public sealed record AssistantContextContribution(
    IReadOnlyCollection<AssistantContextAttachment> Attachments,
    IReadOnlyCollection<AssistantContributionDiagnostic> Diagnostics);
