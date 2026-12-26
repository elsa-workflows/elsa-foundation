using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using static Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.EfStore;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// The stored row of a workflow, which nobody else changes until the transaction ends. Change <see cref="Row"/> and save:
/// the workflow's row in the list follows.
/// </summary>
internal sealed class HeldWorkflow
{
    // What the list shows of a workflow's row. The fault of a parked workflow never changes without its park.
    private static readonly HashSet<string> Listed = [nameof(StoredActor.Status), nameof(StoredActor.Header), nameof(StoredActor.TerminalAt),
        nameof(StoredActor.TerminalRevision), nameof(StoredActor.ParkAt), nameof(StoredActor.ParkRevision), nameof(StoredActor.ParkClearingKind)];

    private readonly EngineDialect _dialect;
    private readonly ActorFoundationDbContext _engine;
    private readonly EntityEntry<StoredActor> _entry;

    /// <summary><paramref name="row"/> has every value that is stored now, except the ones that the caller marks as changed itself.</summary>
    internal HeldWorkflow(EngineDialect dialect, ActorFoundationDbContext engine, StoredActor row)
    {
        (_dialect, _engine, _entry) = (dialect, engine, engine.Attach(row));
    }

    internal StoredActor Row => _entry.Entity;

    /// <summary>The workflow's row without its state, or null when the workflow is gone or deleted.</summary>
    internal static async Task<HeldWorkflow?> HoldAsync(KernelDb db, ActorFoundationDbContext engine, WorkerRoot root, CancellationToken token)
    {
        var dialect = EngineDialect.For(db);
        var stored = await dialect.Hold<StoredActor>(engine, "\"Id\" = {0}", root.Actor)
            .Where(row => row.Partition == root.Partition && row.Tenant == root.Tenant && row.Reference == root.Reference && !row.Retired)
            .Select(row => new StoredActor
            {
                Id = row.Id, Partition = row.Partition, Tenant = row.Tenant, Reference = row.Reference, Header = row.Header, Parent = row.Parent,
                Status = row.Status, Revision = row.Revision, WriteRevision = row.WriteRevision, Suspended = row.Suspended, Fault = row.Fault,
                Jobs = row.Jobs, NextJobGeneration = row.NextJobGeneration, Children = row.Children, CustomHandles = row.CustomHandles,
                TerminalAt = row.TerminalAt, TerminalRevision = row.TerminalRevision,
                ParkAt = row.ParkAt, ParkRevision = row.ParkRevision, ParkJobResult = row.ParkJobResult,
                ParkClearing = row.ParkClearing, ParkClearingKind = row.ParkClearingKind, ParkCleared = row.ParkCleared
            })
            .SingleOrDefaultAsync(token);
        return stored is null ? null : new(dialect, engine, stored);
    }

    /// <summary>Saves everything that changed. False when a row is no longer what it was when it was read. The caller then rolls back.</summary>
    internal async Task<bool> TrySaveAsync(CancellationToken token)
    {
        UpdateListItem();
        try { await _engine.SaveChangesAsync(token); }
        catch (DbUpdateConcurrencyException error)
        {
            if (error.Entries.Any(entry => entry.Entity is ActorListItemEntity))
                throw new StoreFormatException("A workflow is missing from the list.", error);
            return false;
        }
        return true;
    }

    /// <summary>What the list shows of <paramref name="row"/>. A workflow that ended is sorted by its end, any other by <paramref name="listedAt"/>.</summary>
    internal static ActorListItemEntity ListItem(EngineDialect dialect, StoredActor row, long listedAt)
    {
        var header = dialect.ReadListHeader(row.Header!);
        return new()
        {
            Tenant = row.Tenant!, Reference = row.Reference!, Status = row.Status, Type = header.Type, Labels = header.Labels,
            DefinitionKey = header.DefinitionKey, CorrelationKey = header.CorrelationKey, SortAt = row.TerminalAt ?? listedAt,
            EndedAt = row.TerminalAt, TerminalRevision = row.TerminalRevision, ParkAt = row.ParkAt, ParkRevision = row.ParkRevision,
            ParkFault = row.ParkAt is null ? null : row.Fault, ParkResolution = ParkResolutionFor(row.ParkClearingKind)
        };
    }

    private void UpdateListItem()
    {
        _entry.DetectChanges();
        if (!_entry.Properties.Any(property => property.IsModified && Listed.Contains(property.Metadata.Name))) return;
        // A workflow that has not ended keeps the time that the list sorts it by, so any equal value does here.
        var item = _engine.Attach(ListItem(_dialect, (StoredActor)_entry.OriginalValues.ToObject(), listedAt: 0));
        item.CurrentValues.SetValues(ListItem(_dialect, Row, listedAt: 0));
    }
}
