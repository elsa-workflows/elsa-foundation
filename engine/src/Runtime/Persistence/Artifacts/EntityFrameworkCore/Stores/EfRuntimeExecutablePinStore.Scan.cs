using System.Data;
using System.Text.Json;
using Elsa.Persistence.EntityFramework;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using static Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores.EfRuntimeOperationalStoreSupport;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

internal sealed partial class EfRuntimeExecutablePinStore
{
    private async Task AssignOrdinalsAsync(PersistenceScope scope, RuntimeExecutablePinEntity[] pins, CancellationToken token, bool lockAllocation)
    {
        var state = lockAllocation
            ? await AdmissionRowLock.ReadAsync<RuntimeExecutablePinScanEntity>(context, Hash(scope.Value), token,
                keyProperty: nameof(RuntimeExecutablePinScanEntity.ScopeKeyHash), forUpdate: true)
            : await ScanState(scope).SingleOrDefaultAsync(token);
        if (state is null)
        {
            state = NewState(scope);
            context.EngineExecutablePinScans.Add(state);
        }
        RequireScanScope(state, scope);
        state.SchemaVersion = WriteScanVersion(state.SchemaVersion);
        // The same transaction commits the ordinals and the pins, so opening a pass cannot miss a late insert.
        foreach (var pin in pins)
            pin.InsertionOrdinal = state.LastOrdinal = checked(state.LastOrdinal + 1);
    }

    // Shared admission already holds its Foundation and publication authority. On PostgreSQL one statement extends the retention
    // tail and publishes its pins near the commit boundary. Null when the caller has to write them itself.
    private async Task<int?> TryInsertSharedPinsAsync(PersistenceScope scope, RuntimeExecutablePinEntity[] pins, CancellationToken token)
    {
        var version = pins[0].SchemaVersion;
        if (version != RuntimeExecutablePinEfModule.Chain.CurrentVersion || context.Database.ProviderName != EfProviderNames.PostgreSql) return null;

        var quote = context.GetService<ISqlGenerationHelper>();
        var scan = context.Model.FindEntityType(typeof(RuntimeExecutablePinScanEntity))!;
        var pin = context.Model.FindEntityType(typeof(RuntimeExecutablePinEntity))!;
        var scanTable = quote.DelimitIdentifier(scan.GetTableName()!, scan.GetSchema());
        var pinTable = quote.DelimitIdentifier(pin.GetTableName()!, pin.GetSchema());
        var payload = JsonSerializer.Serialize(pins.Select(row => new
        {
            id = row.Id, fingerprint = row.Fingerprint, artifact = row.ArtifactId, artifact_hash = row.ArtifactIdHash, content = row.ContentJson
        }));
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.Transaction = context.Database.CurrentTransaction!.GetDbTransaction();
        if (context.Database.GetCommandTimeout() is { } timeout)
            command.CommandTimeout = timeout;
        command.CommandText = $$"""
            WITH allocation AS (
                UPDATE {{scanTable}} SET "LastOrdinal" = "LastOrdinal" + @count
                WHERE "ScopeKeyHash" = @scope_hash AND "ScopeKey" = @scope_key AND "SchemaVersion" = @version
                    AND "LastOrdinal" BETWEEN 0 AND @last_safe
                RETURNING "LastOrdinal"
            ), inserted AS (
                INSERT INTO {{pinTable}} ("Id", "ScopeKey", "ScopeKeyHash", "Fingerprint", "ArtifactId", "ArtifactIdHash", "ContentJson",
                    "SchemaVersion", "InsertionOrdinal")
                SELECT item.value->>'id', @scope_key, @scope_hash, item.value->>'fingerprint', item.value->>'artifact', item.value->>'artifact_hash', item.value->>'content',
                    @version, allocation."LastOrdinal" - @count + item.ordinal
                FROM allocation
                CROSS JOIN jsonb_array_elements(CAST(@payload AS jsonb)) WITH ORDINALITY item(value, ordinal)
                ORDER BY item.ordinal
                RETURNING 1
            )
            SELECT CASE WHEN EXISTS (SELECT 1 FROM allocation) THEN (SELECT count(*)::integer FROM inserted) END AS "Value"
            """;
        Add("count", pins.Length);
        Add("scope_hash", Hash(scope.Value));
        Add("scope_key", Encode(scope.Value));
        Add("version", version);
        Add("last_safe", long.MaxValue - pins.Length);
        Add("payload", payload);

        // An absent or different-version counter has no writes from the statement. The tracked writer initializes
        // it or applies the normal version and corruption checks. After an allocation every pin has to land.
        return await command.ExecuteScalarAsync(token) switch
        {
            int count => count,
            DBNull => null,
            _ => throw new InvalidOperationException("The shared executable pin statement did not report its row count.")
        };

        void Add(string name, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
    }

    public async ValueTask<IRuntimeExecutablePinScanPage?> ReadScanPageAsync(PersistenceScope scope, int limit,
        CancellationToken cancellationToken = default)
    {
        Bind(scope);
        RuntimeStorePageRequest.ValidateLimit(limit, nameof(limit));
        var scopeKey = Encode(scope.Value);
        var pins = OpenPins(context, scope).Where(row => row.ScopeKey == scopeKey);
        var state = await ScanState(scope).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (state is not null) RequireScanScope(state, scope);
        var position = state?.Through is not null ? Position(state) : await OpenScanAsync(scope, pins, cancellationToken);
        if (position is null) return null;

        var rows = await pins.Where(row => row.InsertionOrdinal > position.After && row.InsertionOrdinal <= position.Through)
            .OrderBy(row => row.InsertionOrdinal).Take(limit + 1).ToArrayAsync(cancellationToken);
        var next = rows.Length > limit ? rows[limit - 1].InsertionOrdinal : (long?)null;
        return new ScanPage(scope, rows.Take(limit).Select(row => Read(row, scope)).ToArray(), position, next);
    }

    public async ValueTask<bool> TryAdvanceScanAsync(PersistenceScope scope, IRuntimeExecutablePinScanPage page,
        CancellationToken cancellationToken = default)
    {
        Bind(scope);
        if (page is not ScanPage selected || selected.Scope != scope)
            throw new ArgumentException("The attempted executable pin page belongs to a different scan scope.", nameof(page));
        var position = selected.Position;
        var next = selected.Next;
        var through = next is null ? (long?)null : position.Through;
        var after = next ?? 0;
        var scopeKey = Encode(scope.Value);
        var schemaVersion = WriteScanVersion(position.SchemaVersion);
        var count = await ScanState(scope).Where(state => state.ScopeKey == scopeKey && state.SchemaVersion == position.SchemaVersion && state.Pass == position.Pass &&
                state.Through == position.Through && state.AfterOrdinal == position.After)
            .ExecuteUpdateAsync(setters => setters.SetProperty(state => state.Through, through)
                .SetProperty(state => state.AfterOrdinal, after)
                .SetProperty(state => state.SchemaVersion, schemaVersion), cancellationToken);
        return count == 1;
    }

    private ValueTask<ScanPosition?> OpenScanAsync(PersistenceScope scope, IQueryable<RuntimeExecutablePinEntity> pins,
        CancellationToken token)
    {
        const string operation = "Opening the executable pin scan";
        return Writes.RunUntilSettledAsync<ScanPosition?>(context, async () =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
            var state = await ScanState(scope).SingleOrDefaultAsync(token);
            if (state is not null) RequireScanScope(state, scope);
            if (state?.Through is not null)
            {
                var current = Position(state);
                await context.RollbackAndClearAsync(transaction);
                return current;
            }

            if (!await pins.AnyAsync(token))
            {
                await context.RollbackAndClearAsync(transaction);
                return (ScanPosition?)null;
            }
            if (state is null)
            {
                state = NewState(scope);
                context.EngineExecutablePinScans.Add(state);
            }
            if (state.AfterOrdinal != 0) throw InvalidScan();

            state.Pass = Guid.NewGuid();
            state.Through = state.LastOrdinal;
            state.SchemaVersion = WriteScanVersion(state.SchemaVersion);
            var position = Position(state);
            return await context.TryCommitAndClearAsync(transaction, Writes, operation, token) is { } conflict
                ? EfWriteAttempt<ScanPosition?>.Retry(conflict) : position;
        }, error => throw new InvalidOperationException("The executable pin scan changed concurrently.", error), token);
    }

    private IQueryable<RuntimeExecutablePinScanEntity> ScanState(PersistenceScope scope)
    {
        var hash = Hash(scope.Value);
        return context.EngineExecutablePinScans.Where(row => row.ScopeKeyHash == hash);
    }

    private static RuntimeExecutablePinScanEntity NewState(PersistenceScope scope) => new()
    {
        ScopeKeyHash = Hash(scope.Value), ScopeKey = Encode(scope.Value)
    };

    private static void RequireScanScope(RuntimeExecutablePinScanEntity state, PersistenceScope scope)
    {
        EfSchemaVersion.EnsureReadable(RuntimeExecutablePinEfModule.Chain, state.SchemaVersion);
        if (state.ScopeKeyHash != Hash(scope.Value) || state.ScopeKey != Encode(scope.Value) || state.LastOrdinal < 0)
            throw InvalidScan();
    }

    private string WriteScanVersion(string current) => RuntimeSchemaWriteVersion.For(context, RuntimeExecutablePinEfModule.SchemaFamily,
        RuntimeExecutablePinEfModule.SchemaVersion, current);

    private static ScanPosition Position(RuntimeExecutablePinScanEntity state)
    {
        if (state.Pass == Guid.Empty || state.Through is not { } through || through < 0 || through > state.LastOrdinal ||
            state.AfterOrdinal < 0 || state.AfterOrdinal > through)
            throw InvalidScan();
        return new(state.Pass, through, state.AfterOrdinal, state.SchemaVersion);
    }

    private static InvalidDataException InvalidScan() => new("The persisted executable pin scan position is invalid.");

    private sealed record ScanPosition(Guid Pass, long Through, long After, string SchemaVersion);
    private sealed record ScanPage(PersistenceScope Scope, IReadOnlyList<RuntimeExecutablePin> Items, ScanPosition Position,
        long? Next) : IRuntimeExecutablePinScanPage
    {
        public bool HasMore => Next is not null;
    }
}
