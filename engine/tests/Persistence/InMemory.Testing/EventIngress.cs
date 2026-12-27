using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Contracts;
using Durable = Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Persistence.InMemory.Testing;

/// <summary>
/// The event route of the built-in foundation's bound ingress. Cancellation releases the reply registration.
/// A request's deliveries remain eligible once they are committed.
/// </summary>
internal sealed class EventIngress(Elsa.Workflows.Engine.Durable.InMemoryStore store, Elsa.Workflows.Engine.Durable.Requests requests, string node)
{
    public ValueTask<Admission> SendAsync(BoundScope scope, Target.Event target, string id, string? payload,
        AddOptions? options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsEventId(id)) return new(new Admission(AdmissionOutcome.Refused, Reason: RefusalReason.InvalidEventId));
        if (!Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsName(target.CorrelationKey) ||
            !Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsContent(payload, Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.EventContentBytes))
            return new(new Admission(AdmissionOutcome.Refused));
        if (options?.DueAt is not null) return new(new Admission(AdmissionOutcome.Refused));
        var accepted = store.AdmitFoundationPublication(scope.Tenant, target.CorrelationKey, id, payload, options?.KeepFor, cancellationToken);
        return new(new Admission(accepted.Duplicate ? AdmissionOutcome.Duplicate : AdmissionOutcome.Accepted)
        {
            Publication = accepted.Event is { FoundationIncarnation: { } incarnation } publication
                ? new(publication.Key[(scope.Tenant.Length + 1)..], publication.Id, incarnation, (PublicationStatus)accepted.Status)
                : null
        });
    }

    public async ValueTask<Reply> RequestAsync(BoundScope scope, Target.Event target, string id, string? payload,
        AddOptions? options, RequestOptions request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsEventId(id)) return Error("invalid event id");
        if (!Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsName(target.CorrelationKey)) return Error("invalid correlation key");
        if (!Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsContent(payload, Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.EventContentBytes)) return Error("event payload too large");
        if (options?.DueAt is not null) return Error("event requests cannot set a due time");

        var now = store.FoundationClock();
        if (request.Deadline <= now) return Error("timeout");
        var open = requests.OpenBound(id, request.Deadline, scope.Tenant, request.Ambient);
        try
        {
            var accepted = store.PublishFoundationEvent(scope.Tenant, target.CorrelationKey, id, payload, options?.KeepFor,
                open.ReplyAddress(node, request.ReleaseBeforeCommit), cancellationToken);
            if (accepted is null) return Error("no waiter");

            return await RequestReplies.WaitAsync(store, requests, open, scope, null, cancellationToken);
        }
        finally
        {
            requests.Disconnect(open);
        }
    }

    public ValueTask SetStartAsync(BoundScope scope, string correlationKey, string wait, StartSpec? spec,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        if (spec is not null)
        {
            Elsa.Workflows.Engine.Durable.HeaderLimits.RequireName(correlationKey, nameof(correlationKey));
            Elsa.Workflows.Engine.Durable.HeaderLimits.RequireName(wait, nameof(wait));
            Elsa.Workflows.Engine.Durable.HeaderLimits.RequireContent(spec.Input, nameof(spec), Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.EventStartInputBytes);
            Elsa.Workflows.Engine.Durable.HeaderLimits.ValidateStart(spec.Type, spec.TypeData, spec.Input);
        }
        var start = spec is null ? null : new Elsa.Workflows.Engine.Durable.StartSpec(spec.Type, spec.TypeData, spec.Input,
            Ephemeral: spec.Ephemeral, History: (Elsa.Workflows.Engine.Durable.History)spec.History);
        store.SetFoundationEventStart(scope.Tenant, correlationKey, wait, start);
        return default;
    }

    private static bool IsEventId(string id) => !id.StartsWith('~') && Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.FitsName(id);

    private static Reply Error(string error) => new(null, null, Error: error);

}
