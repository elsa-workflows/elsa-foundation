using Elsa.Actors.Durable;
using Contract = Elsa.Actors.Core;

namespace Elsa.Actors.Admissions;

/// <summary>The rules every store applies to a start that protects its executable before it is admitted.</summary>
internal static class ProtectedStartRules
{
    /// <summary>How long one protected start may take.</summary>
    internal static readonly TimeSpan OneWayBudget = TimeSpan.FromSeconds(10);

    // Ordinary ingress cannot submit this reserved id or win a protected operation's receipt.
    internal static string OneWayOperation(string operation) => "~prepared-start/1:" + FoundationRootCreator.OperationDigest(operation);

    // The receipt key of a one-way start: the same value for durable admission and for a first turn committed inline.
    internal static string OneWayOperationDigest(string operation) => FoundationRootCreator.OperationDigest(OneWayOperation(operation));

    /// <summary>The operation of the start that an Event target asks for. An Event target starts one workflow.</summary>
    internal static string EventOperation(string target) => "~prepared-event-start/1:" + target;

    /// <summary>
    /// The start a local owner runs for this request, or null when the request cannot be one. An owner runs a start before it is
    /// recorded, so it cannot take one that may have to be refused for the sake of another root.
    /// </summary>
    internal static StartSpec? CreateInlineSpec(string operationId, Contract.StartSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (!FoundationMetadataLimits.IsOutsideMessageId(operationId) || !FoundationMetadataLimits.FitsName(spec.Type) ||
            !spec.Ephemeral || !Enum.IsDefined(spec.History) || spec.ExclusiveKey is not null)
            return null;
        StartSpec start;
        try
        {
            start = new StartSpec(spec.Type, spec.TypeData, spec.Input, Ephemeral: true, History: (History)spec.History,
                Labels: StartLabels.Encode(spec.Labels));
            FoundationRootCreator.RequireCreator(operationId, start);
        }
        catch (Exception error) when (error is MetadataLimitExceeded or ArgumentException) { return null; }
        return start;
    }
}
