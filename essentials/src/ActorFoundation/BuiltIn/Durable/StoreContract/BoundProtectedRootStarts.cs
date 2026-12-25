using Kernel.Durable;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Foundation.Hosting;

/// <param name="readBirthFingerprint">Reads the stored creation fingerprint of an exact root birth in the bound tenant,
/// or null when the store has no birth row for it. A duplicate whose birth differs from this start, or cannot be
/// compared, is a conflict.</param>
internal sealed class BoundProtectedRootStarts(string actorType,
    Func<string, StartSpec, CancellationToken, CancellationToken, Task<Contract.Admission?>> admit,
    Func<string, CancellationToken, Task<string?>> readBirthFingerprint) : IProtectedRootStarts
{
    public async ValueTask<Contract.Admission> StartAsync(string operationId, Contract.StartSpec spec,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operationId);
        ArgumentNullException.ThrowIfNull(spec);
        cancellationToken.ThrowIfCancellationRequested();
        if (spec.Type != actorType || spec.Ephemeral || !Enum.IsDefined(spec.History) ||
            !FoundationMetadataLimits.IsOutsideMessageId(operationId) || !TryEncodeLabels(spec, out var labels))
            return new(Contract.AdmissionOutcome.Refused);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(ProtectedStartRules.OneWayBudget);
        try
        {
            var start = new StartSpec(spec.Type, spec.TypeData, spec.Input, History: (History)spec.History, Labels: labels);
            var admission = await admit(operationId, start, budget.Token, cancellationToken);
            // An operation id names one start. A repeat that would start something else must not be told it is the first.
            if (admission is { Outcome: Contract.AdmissionOutcome.Duplicate, Actor: { } first })
            {
                var fingerprint = await readBirthFingerprint(first.Id, budget.Token);
                if (fingerprint is null ||
                    !StringComparer.Ordinal.Equals(fingerprint, PreparedStartRules.OneWayFingerprint(operationId, start)) &&
                    !StringComparer.Ordinal.Equals(fingerprint, PreparedStartRules.CommittedInlineFingerprint(operationId, spec)))
                    return new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.Conflict);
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
        catch (MetadataLimitExceeded) { return new(Contract.AdmissionOutcome.Refused); }
    }

    private static bool TryEncodeLabels(Contract.StartSpec spec, out string? labels)
    {
        try { labels = StartLabels.Encode(spec.Labels); return true; }
        catch (ArgumentException) { labels = null; return false; }
    }

    private static Contract.Admission Unavailable() =>
        new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.NodeBusy, RetryAfter: TimeSpan.FromSeconds(1));
}
