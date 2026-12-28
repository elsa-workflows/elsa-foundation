using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Durable;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Actors.Core;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class RootAdmission
{
    internal IReadStore Reads { get; } = new ReadStore(create);

    /// <summary>The time of the database, in Unix milliseconds. It bounds how long callers wait for an answer.</summary>
    internal async ValueTask<long> ReadTimeAsync(CancellationToken token)
    {
        await using var db = create();
        return await EngineDialect.For(db).ReadTimeAsync(db, token);
    }

    /// <summary>What seals the selections and the pages that readers of the store get.</summary>
    internal Task<FoundationReadCursor> OpenJournalCursorAsync(CancellationToken token) =>
        Store.RunAsync((store, _) => Task.FromResult(FoundationReadCursor.For(store.Issuer)), token, readOnly: true);
}
