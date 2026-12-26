using System.Text.Json;
using Elsa.Persistence.EntityFramework;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Runtime.Core.StandaloneTriggers.RuntimeKernelScheduleControl;
using static Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores.EfRuntimeOperationalStoreSupport;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

internal sealed partial class EfRuntimeKernelScheduleControlStore(RuntimeDbContext context, IPersistenceAccessContextAccessor access) :
    IRuntimeKernelScheduleControlReader, IRuntimeKernelScheduleControlScanStore
{
    public async ValueTask<RuntimeKernelScheduleControl?> FindAsync(TriggerScope scope, string scheduleKey, CancellationToken cancellationToken = default)
    {
        Bind(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(scheduleKey);
        var id = Identity(scope, scheduleKey);
        var row = await context.KernelScheduleControls.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (row is null) return null;
        var control = ReadScoped(row, scope);
        if (control.ScheduleKey != scheduleKey) throw InvalidControl();
        return control;
    }

    public async ValueTask<string?> ReadTailAsync(TriggerScope scope, CancellationToken cancellationToken = default) =>
        await ScopedControls(scope).OrderByDescending(row => row.Id).Select(row => row.Id).FirstOrDefaultAsync(cancellationToken);

    public ValueTask<RuntimeKernelScheduleControlPage> ListAsync(TriggerScope scope, string? after, int limit, CancellationToken cancellationToken = default) =>
        ReadPageAsync(scope, after, null, limit, cancellationToken);

    public ValueTask<RuntimeKernelScheduleControlPage> ListAsync(TriggerScope scope, string? after, string through, int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(through);
        return ReadPageAsync(scope, after, through, limit, cancellationToken);
    }

    private async ValueTask<RuntimeKernelScheduleControlPage> ReadPageAsync(TriggerScope scope, string? after, string? through,
        int limit, CancellationToken cancellationToken)
    {
        var query = ScopedControls(scope);
        RuntimeStorePageRequest.ValidateLimit(limit, nameof(limit));
        if (after is not null)
        {
            RequireCursor(after, nameof(after));
            query = query.Where(row => string.Compare(row.Id, after) > 0);
        }
        if (through is not null)
        {
            RequireCursor(through, nameof(through));
            query = query.Where(row => string.Compare(row.Id, through) <= 0);
        }
        var page = await query.OrderBy(row => row.Id).Take(limit + 1).ToArrayAsync(cancellationToken);
        return new(page.Take(limit).Select(row => ReadScoped(row, scope)).ToArray(), page.Length > limit ? page[limit - 1].Id : null);
    }

    private IQueryable<RuntimeKernelScheduleControlEntity> ScopedControls(TriggerScope scope)
    {
        Bind(scope);
        var scopeHash = Hash(scope.Persistence.Value);
        var tenantHash = TenantHash(scope);
        return context.KernelScheduleControls.AsNoTracking().Where(row => row.ScopeKeyHash == scopeHash && row.TenantKeyHash == tenantHash);
    }

    private static void RequireCursor(string cursor, string parameter)
    {
        if (cursor.Length != 64 || cursor.AsSpan().IndexOfAnyExcept("0123456789ABCDEF") >= 0)
            throw new ArgumentException("Invalid schedule control cursor.", parameter);
    }

    // Only the activation switch stages these rows, after staging the exact reservation in the same Serializable transaction.
    internal async ValueTask StageAsync(PersistenceScope persistence, string slotId, IReadOnlyList<RuntimeKernelScheduleControl> desired,
        CancellationToken cancellationToken, bool adoptSchedules = false,
        Func<CancellationToken, ValueTask<DateTimeOffset>>? readCutover = null)
    {
        if (context.Database.CurrentTransaction is null || access.Current.RequireScope() != persistence)
            throw new InvalidOperationException("Schedule controls require the owning publication transaction.");
        var pending = desired.ToDictionary(item => Identity(item.Scope, item.ScheduleKey), StringComparer.Ordinal);
        var ids = pending.Keys.ToArray();
        var scopeHash = Hash(persistence.Value);
        var slotHash = Hash(slotId);
        DateTimeOffset? cutover = null;
        var rows = await context.KernelScheduleControls.Where(row => row.ScopeKeyHash == scopeHash &&
            (row.OwnerSlotHash == slotHash || ids.Contains(row.Id))).OrderBy(row => row.Id).ToArrayAsync(cancellationToken);
        foreach (var row in rows)
        {
            var current = Read(row, persistence);
            if (current.Owner is { } active && active.SlotId != slotId)
                throw new TriggerOperationException("route-conflict", "Another published workflow owns this schedule.");
            if (pending.Remove(row.Id, out var replacement))
            {
                if (CanonicalScope(current.Scope) != CanonicalScope(replacement.Scope) || current.ScheduleKey != replacement.ScheduleKey ||
                    current.DefinitionId != replacement.DefinitionId || current.TriggerNode != replacement.TriggerNode)
                    throw InvalidControl();
                if (current.Owner is { Continuity: { } priorContinuity } former &&
                    replacement.Owner is { Continuity: { } nextContinuity } successor &&
                    priorContinuity.Stimulus == nextContinuity.Stimulus)
                {
                    if (former.PublicationRevision == successor.PublicationRevision)
                        replacement = replacement with { Owner = successor with { Continuity = priorContinuity } };
                    else
                    {
                        replacement = await StampAsync(replacement with
                        {
                            Owner = successor with { Continuity = nextContinuity with { Stamp = priorContinuity.Stamp } }
                        });
                        // Freeze the first cutover for an older actor, even if it skips subsequent controls.
                        context.KernelScheduleCutovers.Add(new()
                        {
                            Id = CutoverId(persistence, slotId, former.PublicationRevision, priorContinuity.Stamp),
                            ActivatedAtUtcTicks = cutover!.Value.UtcTicks,
                            SchemaVersion = RuntimeSchemaWriteVersion.For(context, RuntimeKernelScheduleControlEfModule.SchemaFamily,
                                RuntimeKernelScheduleControlEfModule.SchemaVersion)
                        });
                    }
                }
                else replacement = await StampAsync(replacement);

                if (current.Owner != replacement.Owner || current.Scope != replacement.Scope)
                {
                    if (adoptSchedules && current.Owner is not null) throw InvalidControl();
                    if (current.Owner is { } prior && prior.PublicationRevision >= replacement.Owner!.PublicationRevision)
                        throw InvalidControl();
                    Write(row, replacement with { Revision = checked(current.Revision + 1) });
                }
            }
            else if (!adoptSchedules && current.Owner is not null)
                Write(row, current with { Owner = null, Revision = checked(current.Revision + 1) });
            else throw InvalidControl();
        }
        foreach (var (id, control) in pending.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            var row = new RuntimeKernelScheduleControlEntity { Id = id, ScopeKeyHash = scopeHash, TenantKeyHash = TenantHash(control.Scope) };
            Write(row, await StampAsync(control with { Revision = 1 }));
            context.KernelScheduleControls.Add(row);
        }

        async ValueTask<RuntimeKernelScheduleControl> StampAsync(RuntimeKernelScheduleControl control)
        {
            if (control.Owner is not { Continuity: { } continuity } owner) return control;
            if (readCutover is null) throw new InvalidOperationException("A managed schedule needs the Actor Foundation publication clock.");
            cutover ??= await readCutover(cancellationToken);
            return control with { Owner = owner with { Continuity = continuity with { FoundationActivatedAt = cutover.Value } } };
        }
    }

    internal static RuntimeKernelScheduleControl[] Describe(TriggerScope scope, WorkflowActivationSlot slot,
        WorkflowExecutableSourceReference source, IReadOnlyList<WorkflowTriggerBinding> bindings)
    {
        var controls = new List<RuntimeKernelScheduleControl>();
        foreach (var binding in bindings.Where(item => item.StimulusType == RuntimeKernelScheduleOccurrence.ReservationType))
        {
            var node = binding.ExecutableNodeId;
            if (slot.Revision <= 0 || slot.SlotId != WorkflowActivationSlotIdentity.Create(slot.WorkflowDefinitionId, slot.SlotName) ||
                source.Scope != WorkflowExecutableReferenceScope.Published ||
                source.PublicationScope is { } publicationScope && publicationScope != scope.Persistence ||
                scope.TenantId is { } tenant && tenant != scope.Persistence.Value ||
                source.DefinitionId != slot.WorkflowDefinitionId ||
                source.SourceReferenceId != WorkflowActivationReferenceIdentity.Create(source.ActivationId!) ||
                binding.ActivationId != source.ActivationId || binding.SlotId != slot.SlotId ||
                binding.DefinitionId != source.DefinitionId || binding.ArtifactId != source.ArtifactId || binding.ArtifactVersion != source.ArtifactVersion ||
                string.IsNullOrWhiteSpace(node) || string.IsNullOrWhiteSpace(binding.ArtifactHash) ||
                binding.Cardinality != TriggerCardinality.ReservationOnly ||
                !binding.Metadata.TryGetValue(RuntimeKernelScheduleControl.ScheduleKeyMetadata, out var key) ||
                key != LogicalKey(source.DefinitionId, node) || binding.StimulusHash != RuntimeKernelScheduleOccurrence.ReservationKey(key) ||
                binding.TriggerBindingId != WorkflowTriggerBinding.BuildId(source.ActivationId!, source.ArtifactId, node, binding.StimulusHash))
                throw new InvalidDataException("The schedule binding does not match its exact logical key and publication source.");

            var executable = new WorkflowExecutableIdentity(source.ArtifactId, source.DefinitionId, source.DefinitionVersionId,
                source.ArtifactVersion, binding.ArtifactHash);
            var owner = new RuntimeKernelScheduleControlOwner(slot.SlotId, slot.SlotName, source.ActivationId!, slot.Revision,
                source.SourceReferenceId, executable);
            if (binding.Metadata.TryGetValue(ScheduleStimulusMetadata, out var stimulus))
            {
                if (!IsDigest(stimulus)) throw InvalidControl();
                owner = owner with
                {
                    Continuity = new(CompositeId(scope.Persistence.Value, "kernel-schedule-continuity-v1", slot.SlotId, key,
                        source.ActivationId!, slot.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture)), stimulus, default)
                };
            }
            controls.Add(new(scope, key, source.DefinitionId, node, 0, owner));
        }
        if (controls.Select(control => control.ScheduleKey).Distinct(StringComparer.Ordinal).Count() != controls.Count)
            throw new InvalidDataException("One publication cannot describe the same logical schedule twice.");
        return [.. controls];
    }

    private void Bind(TriggerScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (!context.Database.IsRelational() || RequireScope(access) != scope.Persistence.Value)
            throw new InvalidOperationException("The schedule control scope differs from the selected Runtime persistence scope.");
        access.Current.EnsureTenantScope(scope.TenantId);
    }

    private void Write(RuntimeKernelScheduleControlEntity row, RuntimeKernelScheduleControl control)
    {
        row.ContentJson = RuntimeArtifactJson.Serialize(control);
        row.OwnerSlotHash = control.Owner is { } owner ? Hash(owner.SlotId) : null;
        row.Revision = control.Revision;
        row.SchemaVersion = RuntimeSchemaWriteVersion.For(context, RuntimeKernelScheduleControlEfModule.SchemaFamily,
            control.Owner?.Continuity is null ? RuntimeKernelScheduleControlEfModule.InitialSchemaVersion
                : RuntimeKernelScheduleControlEfModule.SchemaVersion, row.SchemaVersion);
    }

    private static RuntimeKernelScheduleControl ReadScoped(RuntimeKernelScheduleControlEntity row, TriggerScope scope)
    {
        var control = Read(row, scope.Persistence);
        return CanonicalScope(control.Scope) == CanonicalScope(scope) ? control : throw InvalidControl();
    }

    private static RuntimeKernelScheduleControl Read(RuntimeKernelScheduleControlEntity row, PersistenceScope physicalScope)
    {
        if (row.Revision <= 0 || EfSchemaVersion.NotReadable(RuntimeKernelScheduleControlEfModule.Chain, row.SchemaVersion))
            throw InvalidControl();
        var control = RuntimeArtifactJson.Deserialize<RuntimeKernelScheduleControl>(row.ContentJson);
        if (control.Scope is null || control.Scope.Persistence != physicalScope || control.Revision != row.Revision ||
            string.IsNullOrWhiteSpace(control.DefinitionId) || string.IsNullOrWhiteSpace(control.TriggerNode) ||
            control.ScheduleKey != LogicalKey(control.DefinitionId, control.TriggerNode) || row.Id != Identity(control.Scope, control.ScheduleKey) ||
            row.ScopeKeyHash != Hash(physicalScope.Value) || row.TenantKeyHash != TenantHash(control.Scope) ||
            (control.Owner is { } owner ? !MatchesOwner(row, control.DefinitionId, owner) : row.OwnerSlotHash is not null) ||
            control.Owner?.Continuity is { } continuity &&
            (row.SchemaVersion == RuntimeKernelScheduleControlEfModule.InitialSchemaVersion || !IsDigest(continuity.Stamp) ||
             !IsDigest(continuity.Stimulus) || continuity.FoundationActivatedAt <= DateTimeOffset.UnixEpoch))
            throw InvalidControl();
        return control;
    }

    private static bool MatchesOwner(RuntimeKernelScheduleControlEntity row, string definition, RuntimeKernelScheduleControlOwner owner) =>
        owner.PublicationRevision > 0 && owner.Executable is { } executable && executable.DefinitionId == definition &&
        !string.IsNullOrWhiteSpace(owner.SlotName) && !string.IsNullOrWhiteSpace(owner.ActivationId) &&
        owner.SlotId == WorkflowActivationSlotIdentity.Create(definition, owner.SlotName) &&
        owner.SourceReferenceId == WorkflowActivationReferenceIdentity.Create(owner.ActivationId) && row.OwnerSlotHash == Hash(owner.SlotId);

    private static string LogicalKey(string definition, string node) => $"schedule:{definition}:{node}";

    private static string TenantHash(TriggerScope scope) => Hash(JsonSerializer.Serialize(CanonicalScope(scope).TenantId));

    private static string Identity(TriggerScope scope, string key) =>
        CompositeId(scope.Persistence.Value, "kernel-schedule-control-v1", JsonSerializer.Serialize(CanonicalScope(scope).TenantId), key);

    internal static string CutoverId(PersistenceScope persistence, string slotId, long revision, string continuity) =>
        CompositeId(persistence.Value, "kernel-schedule-cutover-v1", slotId,
            revision.ToString(System.Globalization.CultureInfo.InvariantCulture), continuity);

    private static bool IsDigest(string? value) => value is { Length: 64 } && value.AsSpan().IndexOfAnyExcept("0123456789ABCDEF") < 0;

    private static InvalidDataException InvalidControl() => new("A schedule control differs from its physical identity or authority.");
}
