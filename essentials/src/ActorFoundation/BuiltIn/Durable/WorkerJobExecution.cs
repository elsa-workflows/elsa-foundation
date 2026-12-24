using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Durable;

internal static class WorkerJobExecution
{
    // The calling worker already holds a grant. Only its first committed entry can invoke the callback.
    // Staging and workflow acceptance are separate operations.
    internal static async Task<JobFinished?> TryExecuteQualifiedWorkerJobAsync(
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
            if (approvedHost is not null && (binding.TypeData != approvedTypeData || binding.Model != approvedHost.Type ||
                binding.Parent is not null || binding.Generated is not null)) return null;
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

    internal static async Task<JobFinished> InvokeAsync(WorkerJobGrant grant, ActorAdapter adapter, WorkerEntry entry, CancellationToken token,
        Contract.IActorType? approvedHost = null)
    {
        var job = grant.Job;
        var binding = entry.Binding;
        var ticket = entry.Ticket;
        var context = new JobContext(entry.Target, ticket.Key, ticket.Arguments, job.Creation, grant.AttemptNumber, ticket.Deadline)
        {
            FoundationRoot = new(job.Tenant, binding.Reference, new(binding.TypeData, binding.Labels.ToDictionary(StringComparer.Ordinal))),
            QualifiedAttemptId = grant.Attempt
        };
        token.ThrowIfCancellationRequested();
        string? value = null, error = null;
        try { value = JobResultEncoding.Value(await adapter.ExecuteJobAsync(binding.Model, context, token, approvedHost)); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (JobResultEncoding.LimitExceeded) { error = JobResultEncoding.Error; }
        catch (Exception failure) { error = JobResultEncoding.HandlerFailure(failure); }
        token.ThrowIfCancellationRequested();
        return new(job.Key, value, error);
    }
}
