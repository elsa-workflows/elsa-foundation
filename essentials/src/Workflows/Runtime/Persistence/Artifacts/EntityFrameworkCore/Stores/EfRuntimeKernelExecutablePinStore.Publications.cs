using System.Data;
using System.Data.Common;
using Elsa.Persistence.EntityFramework;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

// The owners' group commit (#6350): the first turns of several publications in one Runtime transaction.
internal sealed partial class EfRuntimeKernelExecutablePinStore
{
    async ValueTask<bool> IAtomicPublishedExecutablePins.TryAdmitProtectedAsync(
        IReadOnlyList<(IReadOnlyCollection<RuntimeKernelExecutablePin> Pins, AtomicPublishedExecutableAuthority Authority)> publications,
        Func<DbTransaction, CancellationToken, ValueTask<bool>> admit, Func<bool>? canCommit, CancellationToken budget, CancellationToken caller)
    {
        ArgumentNullException.ThrowIfNull(publications);
        ArgumentNullException.ThrowIfNull(admit);
        if (publications.Count == 0) throw new ArgumentException("At least one publication is admitted.", nameof(publications));
        var scope = Bind();
        var births = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (pins, authority) in publications)
        {
            ArgumentNullException.ThrowIfNull(pins);
            ArgumentNullException.ThrowIfNull(authority);
            RuntimeStorePageRequest.ValidateLimit(pins.Count, nameof(publications));
            foreach (var pin in pins)
            {
                Validate(pin, scope);
                if (pin.IsolatedTenant is not null)
                    throw new ArgumentException("An isolated executable pin requires an exact Test Run authority.", nameof(publications));
                if (!births.Add(Identity(pin))) throw new ArgumentException("An actor birth can be admitted only once in a batch.", nameof(publications));
            }
            if (pins.Count == 0 || pins.Select(pin => pin.Executable.ArtifactId).Distinct(StringComparer.Ordinal).Count() != 1)
                throw new ArgumentException("The starts of one publication name one executable.", nameof(publications));
        }
        if (context.Database.ProviderName != EfProviderNames.PostgreSql || context.Database.CurrentTransaction is not null ||
            context.ChangeTracker.HasChanges())
            throw new NotSupportedException("Admitting several publications at once requires one clean PostgreSQL Runtime transaction.");
        var physical = RequirePhysicalSourceStore();
        // One order for every transaction that takes these locks: slots and their sources by slot, then protection rows.
        var ordered = publications.OrderBy(publication => publication.Authority.DefinitionId, StringComparer.Ordinal)
            .ThenBy(publication => publication.Authority.SlotName, StringComparer.Ordinal)
            .ThenBy(publication => publication.Authority.SourceReferenceId, StringComparer.Ordinal).ToArray();
        var artifacts = ordered.Select(publication => publication.Pins.First().Executable.ArtifactId)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        return await Writes.RunAsync(context, TryAdmitAsync,
            error =>
            {
                budget.ThrowIfCancellationRequested();
                throw new TimeoutException("The Runtime admission of several publications exceeded its write retry budget.", error);
            }, budget);

        async ValueTask<bool> TryAdmitAsync()
        {
            budget.ThrowIfCancellationRequested();
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, budget);
            try
            {
                var sources = new List<WorkflowExecutableSourceReference>(ordered.Length);
                foreach (var (pins, authority) in ordered)
                {
                    var slot = await EfAdmissionTargetFence.ReadLockedSlotAsync(context, scope.Value, authority.DefinitionId, authority.SlotName, budget);
                    if (slot is null || await physical.ReadPhysicalMaintenanceSourceAsync(scope.Value, authority.SourceReferenceId, budget,
                            shareLock: true) is not { Value: var source } ||
                        !MatchesPublication(pins, slot, source) || !authority.Matches(slot, source) || !source.IsLive(clock.GetUtcNow()))
                        return false;
                    sources.Add(source);
                }
                foreach (var artifact in artifacts)
                    if (!await EfRuntimeKernelExecutableProtections.IsOpenAsync(context, scope.Value, artifact, shareLock: true, budget))
                        return false;
                if (!await WriteSharedAdmissionAsync(transaction, admit, budget)) return false;
                if (sources.Any(source => !source.IsLive(clock.GetUtcNow())) || canCommit?.Invoke() == false) return false;
                budget.ThrowIfCancellationRequested();
                await transaction.CommitAsync(caller);
                return true;
            }
            finally { context.ChangeTracker.Clear(); }
        }
    }

    // Calls the Actor Foundation write on this transaction. The borrowed Actor DbContext pins its own namespace with
    // SET LOCAL, so the original Runtime path is restored before any Runtime row is resolved again, also when the
    // modules use different schemas.
    private async ValueTask<bool> WriteSharedAdmissionAsync(IDbContextTransaction transaction,
        Func<DbTransaction, CancellationToken, ValueTask<bool>> admit, CancellationToken token)
    {
        var path = await context.Database.SqlQueryRaw<string>("""SELECT pg_catalog.current_setting('search_path') AS "Value" """)
            .SingleAsync(token);
        if (!await admit(transaction.GetDbTransaction(), token)) return false;
        await context.Database.ExecuteSqlInterpolatedAsync($"""SELECT pg_catalog.set_config('search_path', {path}, true)""", token);
        return true;
    }
}
