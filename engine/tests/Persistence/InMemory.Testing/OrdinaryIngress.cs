using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Durable = Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Persistence.InMemory.Testing;

/// <summary>The bound one-way routes that target one exact actor life.</summary>
internal sealed class OrdinaryIngress(Elsa.Workflows.Engine.Durable.InMemoryStore store)
{
    public ValueTask<Admission> SendAsync(BoundScope scope, Target.Start target, string id, AddOptions? options = null,
        CancellationToken cancellationToken = default, string? replyTo = null, Elsa.Workflows.Engine.Durable.InMemoryStartOwner? inlineOwner = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Elsa.Workflows.Engine.Durable.InMemoryStore.IsOutsideMessageId(id) || !Elsa.Workflows.Engine.Durable.HeaderLimits.FitsStart(target.Spec.Type, target.Spec.TypeData, target.Spec.Input))
            return new(new Admission(AdmissionOutcome.Refused));

        var receipt = store.AdmitGeneratedFoundationStart(scope.Tenant, id, Start(target.Spec), options?.DueAt, options?.KeepFor, replyTo, inlineOwner);
        var outcome = receipt.Duplicate ? AdmissionOutcome.Duplicate : AdmissionOutcome.Accepted;
        return new(new Admission(outcome, new ActorRef(receipt.Reference)));
    }

    public ValueTask<Admission> SendAsync(BoundScope scope, Target.Ref target, string id, string kind, string? payload = null,
        AddOptions? options = null, CancellationToken cancellationToken = default, string? replyTo = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Elsa.Workflows.Engine.Durable.InMemoryStore.IsOutsideMessageId(id) || !IsOrdinary(kind))
            return new(new Admission(AdmissionOutcome.Refused));

        var added = store.AddFoundationMessage(scope.Tenant, target.Actor.Id, id, kind, payload, options?.DueAt, options?.KeepFor,
            replyTo: replyTo);
        return new(added switch
        {
            true => new Admission(AdmissionOutcome.Accepted, target.Actor),
            false => new Admission(AdmissionOutcome.Duplicate, target.Actor),
            null => new Admission(AdmissionOutcome.Refused)
        });
    }

    public ValueTask<Admission> SendAsync(BoundScope scope, Target.Key target, string id, string kind, string? payload = null,
        AddOptions? options = null, CancellationToken cancellationToken = default, string? replyTo = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        if (target.Spec is { } start ? !Elsa.Workflows.Engine.Durable.HeaderLimits.FitsStart(start.Type, start.TypeData, start.Input) : !IsOrdinary(kind))
            return new(new Admission(AdmissionOutcome.Refused));

        var receipt = store.AdmitFoundationKey(scope.Tenant, target.CallerKey, id, kind, payload,
            target.Spec is { } spec ? Start(spec) : null, options?.DueAt, options?.KeepFor, replyTo);
        return new(receipt.Outcome switch
        {
            Elsa.Workflows.Engine.Durable.FoundationKeyAdmission.Outcome.Accepted => new Admission(AdmissionOutcome.Accepted, new ActorRef(receipt.Reference!)),
            Elsa.Workflows.Engine.Durable.FoundationKeyAdmission.Outcome.Duplicate => new Admission(AdmissionOutcome.Duplicate, new ActorRef(receipt.Reference!)),
            Elsa.Workflows.Engine.Durable.FoundationKeyAdmission.Outcome.Conflict => new(AdmissionOutcome.Refused, Reason: RefusalReason.Conflict),
            Elsa.Workflows.Engine.Durable.FoundationKeyAdmission.Outcome.Repeat => new Admission(AdmissionOutcome.Refused, Reason: RefusalReason.Repeat),
            Elsa.Workflows.Engine.Durable.FoundationKeyAdmission.Outcome.ObligationOutstanding => new(AdmissionOutcome.Refused, Reason: RefusalReason.ObligationOutstanding),
            _ => new Admission(AdmissionOutcome.Refused)
        });
    }

    private static bool IsOrdinary(string kind) => Elsa.Workflows.Engine.Durable.FoundationMetadataLimits.IsOrdinaryKind(kind);

    private static Elsa.Workflows.Engine.Durable.StartSpec Start(StartSpec spec) =>
        new(spec.Type, spec.TypeData, spec.Input, Ephemeral: spec.Ephemeral, History: (Elsa.Workflows.Engine.Durable.History)spec.History);
}
