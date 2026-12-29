using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>The module's classification of already captured standalone request material.</summary>
public enum RuntimePreparedRequestKind
{
    Unrecognized,
    Unsupported,
    FanOut,
    RetainedResponse
}

/// <summary>A module's detached, exact key and match stamps for a candidate in a prepared request cohort.</summary>
public sealed record RuntimePreparedRequestWait(string Key, string? Payload, string? RequiredSuffix = null, string? AlternateSuffix = null);

/// <summary>Interprets a module-owned prepared request. The runtime still owns admission and receipt evidence.</summary>
public interface IRuntimePreparedRequestAdapter
{
    RuntimePreparedRequestKind Classify(RuntimeStandaloneIngressSource source);

    bool QualifiesAcceptedRoute(RuntimeIngressWaitCandidate candidate, bool requireIndependentTarget);

    IReadOnlyList<RuntimePreparedRequestWait>? ReadWaits(RuntimeStandaloneIngressSource source, bool requireCurrentRoute);

    string WaitDeliveryOperationDomain { get; }

    string WaitAuthorityConflictCode { get; }
}
