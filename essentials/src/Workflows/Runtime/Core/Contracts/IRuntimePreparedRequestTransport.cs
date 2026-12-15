using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>A module's detached, exact key and match stamps for one candidate in a prepared request cohort.</summary>
public sealed record RuntimePreparedRequestWait(string Key, string? Payload, string? RequiredSuffix = null, string? AlternateSuffix = null);

/// <summary>Supplies a prepared request's opaque wait plan and interprets its committed reply.</summary>
public interface IRuntimePreparedRequestTransport
{
    /// <summary>Whether an existing served route precludes a new independent handoff.</summary>
    bool HasServedRoute(string method, string path);

    /// <summary>Reconstructs a detached wait plan. Before accepting a new source, the plan must agree with the served route.</summary>
    IReadOnlyList<RuntimePreparedRequestWait>? ReadWaits(RuntimeStandaloneIngressSource source, bool requireCurrentRoute);

    /// <summary>Decodes a retained response from a previously admitted source.</summary>
    RuntimeStandaloneHttpResponse ReadResponse(string actor, JsonElement payload);
}
