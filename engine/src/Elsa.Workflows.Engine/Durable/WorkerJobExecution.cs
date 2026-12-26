using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Durable;

/// <summary>How one attempt at a job ended.</summary>
/// <param name="Finished">What the job reports to its workflow when it does not run again.</param>
/// <param name="RetryAfter">How long the failed job waits for its next attempt, or null when this attempt ends the job.</param>
internal sealed record JobOutcome(JobFinished Finished, TimeSpan? RetryAfter);

internal static class WorkerJobExecution
{
    // The calling worker already holds a grant. Only its first committed entry can invoke the callback.
    // Staging and workflow acceptance are separate operations.
    internal static async Task<JobOutcome?> TryExecuteQualifiedWorkerJobAsync(
        this IWorkerJobStore store, WorkerJobGrant grant, string worker, ActorAdapter adapter, CancellationToken token, string? expectedPayload = null,
        WorkerCallbackBinding? binding = null, Contract.IActorType? approvedHost = null)
    {
        var job = grant.Job;
        if (job.Creation != 1 || worker != grant.Worker || !adapter.OwnsQualifiedWorkerResults(store.WorkerIssuer)) return null;

        var approvedTypeData = binding?.TypeData;
        if (approvedHost is not null && (binding is null || expectedPayload is null || binding.Model != approvedHost.Type)) return null;

        // Local discovery already has these facts. A worker receiving only a grant reads them here.
        // Authored eligibility may block. Do not retain a store lock while it runs.
        binding ??= await store.ReadWorkerBindingAsync(grant, token, expectedPayload: expectedPayload);
        // The workflow can change labels during routing or eligibility. Re-evaluate once
        // on a changed header, with the original grant, ticket and cancellation budget.
        for (var check = 0; check < 2 && binding is not null; check++)
        {
            token.ThrowIfCancellationRequested();
            if (approvedHost is not null && (binding.TypeData != approvedTypeData || binding.Model != approvedHost.Type)) return null;
            var header = new Contract.ActorHeader(new(binding.Reference), binding.Model, job.Tenant,
                Contract.ActorStatus.Running, binding.Fault, null, null, binding.TypeData, binding.Labels.ToDictionary(StringComparer.Ordinal));
            if (!adapter.AcceptsQualifiedWorkerCallback(header, binding.Parent))
            {
                if (check != 0) return null;
                binding = await store.ReadWorkerBindingAsync(grant, token, binding, expectedPayload);
                continue;
            }
            var result = await store.TryEnterAsync(grant, binding, expectedPayload, token);
            if (result.Entered is { } entry) return await InvokeAsync(grant, adapter, entry, token, approvedHost);
            binding = result.Changed;
        }
        return null;
    }

    private static async Task<JobOutcome> InvokeAsync(WorkerJobGrant grant, ActorAdapter adapter, WorkerEntry entry, CancellationToken token,
        Contract.IActorType? approvedHost = null)
    {
        var job = grant.Job;
        var binding = entry.Binding;
        var ticket = entry.Ticket;
        var context = new JobContext(entry.Target, ticket.Key, ticket.Arguments, job.Creation, grant.AttemptNumber, ticket.Deadline)
        {
            FoundationRoot = new(job.Tenant, binding.Reference, new(binding.TypeData, binding.Labels.ToDictionary(StringComparer.Ordinal))),
            QualifiedAttemptId = grant.Attempt, FailedAttempts = entry.FailedAttempts
        };
        token.ThrowIfCancellationRequested();
        string? value = null, error = null;
        TimeSpan? retryAfter = null;
        // A result that arrives despite the cancellation still counts. A failure may be caused by it.
        try
        {
            var result = await adapter.ExecuteJobAsync(binding.Model, context, token, approvedHost);
            if (result is Contract.RetryableJobFailure retryable)
            {
                retryAfter = retryable.RetryAfter;
                if (retryable.Error is not null) error = JobResultEncoding.HandlerFailure(retryable.Error);
                result = retryable.Result;
            }
            if (error is null) value = JobResultEncoding.Value(result);
        }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        catch (JobResultEncoding.LimitExceeded) { error = JobResultEncoding.Error; }
        catch (Exception failure) { error = JobResultEncoding.HandlerFailure(failure); }
        return new(new(job.Key, value, error), retryAfter);
    }
}
