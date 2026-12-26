using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Durable;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class RootAdmission
{
    /// <summary>The time of the database, in Unix milliseconds. It bounds how long callers wait for an answer.</summary>
    internal async ValueTask<long> ReadTimeAsync(CancellationToken token)
    {
        await using var db = create();
        return await EngineDialect.For(db).ReadTimeAsync(db, token);
    }

    /// <summary>What seals the selections and the pages that readers of the store get.</summary>
    internal Task<FoundationReadCursor> OpenJournalCursorAsync(CancellationToken token) =>
        _store.RunAsync((store, _) => Task.FromResult(FoundationReadCursor.For(store.Issuer)), token, readOnly: true);

    /// <summary>The fingerprint of the start that created a workflow, or null when the store does not have the workflow.</summary>
    /// <remarks>Only a duplicate protected start reads this, so an accepted start keeps its round trips.</remarks>
    internal Task<string?> ReadRootBirthFingerprintAsync(string tenant, string reference, CancellationToken token) =>
        _store.RunAsync((store, ct) => store.Engine.Set<RootBirthEntity>()
            .Where(birth => birth.Tenant == tenant && birth.Reference == reference).Select(birth => birth.Fingerprint).SingleOrDefaultAsync(ct),
            token, readOnly: true);

    /// <summary>The status of a workflow, or null when it has not run yet or does not exist.</summary>
    internal Task<Contract.ActorStatus?> ReadStatusAsync(string tenant, string reference, CancellationToken token) =>
        _store.RunAsync((store, ct) => (
            from birth in store.Engine.Set<RootBirthEntity>()
            join workflow in store.Engine.Set<StoredActor>() on birth.Actor equals workflow.Id
            where birth.Tenant == tenant && birth.Reference == reference
            select (Contract.ActorStatus?)workflow.Status).SingleOrDefaultAsync(ct), token, readOnly: true);
}
