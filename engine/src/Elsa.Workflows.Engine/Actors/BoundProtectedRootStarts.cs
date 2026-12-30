using Elsa.Actors.Admissions;
using Elsa.Actors.Durable;
using Elsa.Workflows.Engine.Durable;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Actors;

/// <param name="readBirthFingerprint">Reads the stored creation fingerprint of an exact root birth in the bound tenant,
/// or null when the store has no birth row for it. A duplicate whose birth differs from this start, or cannot be
/// compared, is a conflict.</param>
internal sealed class BoundProtectedRootStarts(string actorType,
    Func<string, StartSpec, CancellationToken, CancellationToken, Task<ActorCore.Admission?>> admit,
    Func<string, CancellationToken, Task<string?>> readBirthFingerprint) : IProtectedRootStarts
{
    public async ValueTask<ActorCore.Admission> StartAsync(string operationId, ActorCore.StartSpec spec,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operationId);
        ArgumentNullException.ThrowIfNull(spec);
        cancellationToken.ThrowIfCancellationRequested();
        if (spec.Type != actorType || spec.Ephemeral || !Enum.IsDefined(spec.History) ||
            !FoundationMetadataLimits.IsOutsideMessageId(operationId) || !StartLabels.TryEncode(spec.Labels, out var labels))
            return new(ActorCore.AdmissionOutcome.Refused);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(InlineStartRules.OneWayBudget);
        try
        {
            var start = StartSpec.ForRoot(spec, labels);
            var admission = await admit(operationId, start, budget.Token, cancellationToken);
            // An operation id names one start. A repeat that would start something else must not be told it is the first.
            if (admission is { Outcome: ActorCore.AdmissionOutcome.Duplicate, Actor: { } first })
            {
                var fingerprint = await readBirthFingerprint(first.Id, budget.Token);
                if (fingerprint is null ||
                    !StringComparer.Ordinal.Equals(fingerprint, PreparedStartRules.OneWayFingerprint(operationId, start)) &&
                    !StringComparer.Ordinal.Equals(fingerprint, PreparedStartRules.CommittedInlineFingerprint(operationId, spec)))
                    return new(ActorCore.AdmissionOutcome.Refused, Reason: ActorCore.RefusalReason.Conflict);
            }
            if (admission is not null) return admission;
            cancellationToken.ThrowIfCancellationRequested();
            return Unavailable();
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return Unavailable();
        }
        catch (RootAdmissionRefused refusal) { return refusal.Admission; }
        catch (MetadataLimitExceeded) { return new(ActorCore.AdmissionOutcome.Refused); }
    }

    private static ActorCore.Admission Unavailable() =>
        new(ActorCore.AdmissionOutcome.Refused, Reason: ActorCore.RefusalReason.NodeBusy, RetryAfter: TimeSpan.FromSeconds(1));
}
