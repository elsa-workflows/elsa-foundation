using Elsa.Weaver.Core.Contributions;
using Elsa.Weaver.Core.Tools;

namespace Elsa.Weaver.Core.Context;

public interface IWeaverContextProvider
{
    WeaverContextProviderDescriptor Descriptor { get; }

    string ScopeKind => Descriptor.ScopeKind;

    ValueTask<WeaverContextContribution> CollectAsync(WeaverContextRequest request, CancellationToken cancellationToken = default);

    /// <summary>Re-admits this source's retained evidence under current native authority; no effects may be executed.</summary>
    /// <remarks>The default refuses disclosure. Success authorizes supplied historical evidence/results unchanged;
    /// the returned attachments may omit obsolete current context. Implementations must not downgrade authority failures to optional limitations.</remarks>
    ValueTask<WeaverContextContribution> AdmitDisclosureAsync(WeaverContextDisclosureRequest request, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(new WeaverContextContribution([], [new(Descriptor.Id, "weaver.context.disclosure_unavailable",
            "The installed context source cannot establish current disclosure authority. Start a fresh request after updating the module.", true)]));
}

/// <summary>Installed context source identity and the client schemas it can admit.</summary>
public sealed record WeaverContextProviderDescriptor(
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

public sealed record WeaverContextRequest(
    string SessionId,
    string ScopeKind,
    IReadOnlyDictionary<string, string> Inputs)
{
    public WeaverResourceTarget? Target { get; init; }
    public IReadOnlyCollection<WeaverContextAttachment> CallerAttachments { get; init; } = [];
    public WeaverClientBinding? Client { get; init; }
    /// <summary>Server-only retained evidence admission; caller attachments cannot select this phase.</summary>
    public WeaverContextDisclosureRequest? Disclosure { get; init; }
}

public sealed record WeaverContextContribution(
    IReadOnlyCollection<WeaverContextAttachment> Attachments,
    IReadOnlyCollection<WeaverContributionDiagnostic> Diagnostics);
