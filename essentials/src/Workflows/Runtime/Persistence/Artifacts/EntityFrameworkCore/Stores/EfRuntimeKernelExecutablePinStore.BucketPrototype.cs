using System.Data.Common;
using System.Text.Json;
using Elsa.Persistence.EntityFramework;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using static Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores.EfRuntimeOperationalStoreSupport;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

internal sealed partial class EfRuntimeKernelExecutablePinStore
{
    // Band zero retains existing pin ordinals and pins written through the ordinary provider path.
    private const int BucketCount = 16;
    private const long BucketWidth = 1L << 54;
    private static readonly bool EnablePinBuckets =
        Environment.GetEnvironmentVariable("ELSA_EXPERIMENTAL_SHARDED_RETENTION") == "1";

    internal const string BucketPrototypeSchema = """
        -- Disposable PostgreSQL schema for the prototype. Apply before enabling the feature flag.
        CREATE TABLE "RuntimeKernelExecutablePinBuckets" (
            "ScopeKeyHash" text NOT NULL,
            "ScopeKey" text NOT NULL,
            "Bucket" integer NOT NULL CHECK ("Bucket" BETWEEN 1 AND 16),
            "Tail" bigint NOT NULL CHECK ("Tail" BETWEEN 1 AND 18014398509481983),
            PRIMARY KEY ("ScopeKeyHash", "Bucket")
        );

        CREATE TABLE "RuntimeKernelExecutablePinBucketSweeps" (
            "ScopeKeyHash" text PRIMARY KEY,
            "ScopeKey" text NOT NULL,
            "Pass" uuid,
            "Through" bigint[],
            "AfterOrdinal" bigint NOT NULL DEFAULT 0 CHECK ("AfterOrdinal" >= 0),
            "AfterId" text,
            CHECK (("Pass" IS NULL) = ("Through" IS NULL)),
            CHECK ("Through" IS NULL OR cardinality("Through") = 17),
            CHECK ("Pass" IS NOT NULL OR ("AfterOrdinal" = 0 AND "AfterId" IS NULL))
        );
        """;

    private bool UsesPinBuckets => EnablePinBuckets && context.Database.ProviderName == EfProviderNames.PostgreSql;

    internal async Task<int> InsertBucketPinsAsync(PersistenceScope scope, RuntimeKernelExecutablePinEntity[] pins,
        string pinTable, CancellationToken token)
    {
        var payload = JsonSerializer.Serialize(pins.Select(row => new
        {
            id = row.Id, fingerprint = row.Fingerprint, artifact = row.ArtifactId, content = row.ContentJson
        }));
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.Transaction = context.Database.CurrentTransaction!.GetDbTransaction();
        if (context.Database.GetCommandTimeout() is { } timeout) command.CommandTimeout = timeout;
        command.CommandText = $$"""
            WITH input AS MATERIALIZED (
                SELECT x.*, strpos('0123456789ABCDEF', left(x.id, 1)) AS bucket
                FROM jsonb_to_recordset(CAST(@payload AS jsonb)) AS x(id text, fingerprint text, artifact text, content text)
            ), numbered AS MATERIALIZED (
                SELECT input.*, row_number() OVER (PARTITION BY bucket ORDER BY id) AS ordinal,
                    count(*) OVER (PARTITION BY bucket) AS count
                FROM input
            ), allocation AS (
                INSERT INTO "RuntimeKernelExecutablePinBuckets" AS current ("ScopeKeyHash", "ScopeKey", "Bucket", "Tail")
                SELECT @hash, @scope, bucket, max(count) FROM numbered GROUP BY bucket ORDER BY bucket
                ON CONFLICT ("ScopeKeyHash", "Bucket") DO UPDATE SET "Tail" = current."Tail" + excluded."Tail"
                WHERE current."ScopeKey" = excluded."ScopeKey"
                    AND current."Tail" <= @width - 1 - excluded."Tail"
                RETURNING "Bucket", "Tail"
            ), inserted AS (
                INSERT INTO {{pinTable}} ("Id", "ScopeKey", "ScopeKeyHash", "Fingerprint", "ArtifactId", "ContentJson",
                    "SchemaVersion", "Revision", "InsertionOrdinal", "ReleasedAtUtcTicks")
                SELECT n.id, @scope, @hash, n.fingerprint, n.artifact, n.content, @version, 1,
                    n.bucket * @width + a."Tail" - n.count + n.ordinal, NULL
                FROM numbered n JOIN allocation a ON a."Bucket" = n.bucket
                ORDER BY n.bucket, n.ordinal
                RETURNING 1
            )
            SELECT count(*)::integer FROM inserted
            """;
        AddPinParameter(command, "hash", Hash(scope.Value));
        AddPinParameter(command, "scope", Encode(scope.Value));
        AddPinParameter(command, "width", BucketWidth);
        AddPinParameter(command, "payload", payload);
        AddPinParameter(command, "version", pins[0].SchemaVersion);
        return (int)(await command.ExecuteScalarAsync(token)
            ?? throw new InvalidDataException("The executable pin bucket writer did not report its row count."));
    }

    private async ValueTask<IRuntimeKernelExecutablePinScanPage?> ReadBucketPageAsync(PersistenceScope scope, int limit,
        CancellationToken token)
    {
        var sweep = await ReadSweepAsync(scope, token);
        if (sweep?.Pass is null) sweep = await OpenSweepAsync(scope, token);
        if (sweep is null || sweep.Pass is null) return null;
        var through = sweep.Through;
        if (sweep.Pass == Guid.Empty || through is null ||
            through.Length != BucketCount + 1 || through.Any(tail => tail < 0 || tail >= BucketWidth) ||
            sweep.AfterOrdinal < 0 || sweep.AfterOrdinal >= (BucketCount + 1) * BucketWidth ||
            sweep.AfterId is null && sweep.AfterOrdinal != 0 ||
            sweep.AfterId is { } saved && (saved.Length != 64 || saved.AsSpan().IndexOfAnyExcept("0123456789ABCDEF") >= 0))
            throw InvalidScan();

        var firstBucket = (int)(sweep.AfterOrdinal / BucketWidth);
        if (sweep.AfterOrdinal - firstBucket * BucketWidth > through[firstBucket]) throw InvalidScan();
        var encoded = Encode(scope.Value);
        var pins = OpenPins(context, scope).Where(row => row.ScopeKey == encoded);
        var rows = new List<RuntimeKernelExecutablePinEntity>();
        for (var bucket = firstBucket; bucket <= BucketCount && rows.Count <= limit; bucket++)
        {
            if (bucket != 0 && through[bucket] == 0) continue;
            var start = bucket * BucketWidth;
            var lower = bucket == firstBucket ? sweep.AfterOrdinal : start + 1;
            var upper = start + through[bucket];
            var eligible = pins.Where(row => row.InsertionOrdinal >= lower && row.InsertionOrdinal <= upper);
            if (bucket == firstBucket && sweep.AfterId is { } after)
                eligible = eligible.Where(row => row.InsertionOrdinal > lower ||
                    row.InsertionOrdinal == lower && string.Compare(row.Id, after) > 0);
            rows.AddRange(await eligible.OrderBy(row => row.ReleasedAtUtcTicks).ThenBy(row => row.InsertionOrdinal)
                .ThenBy(row => row.Id).Take(limit + 1 - rows.Count).ToArrayAsync(token));
        }
        var next = rows.Count > limit ? rows[limit - 1] : null;
        return new BucketPage(scope, rows.Take(limit).Select(row => ReadOpen(row, scope)).ToArray(),
            sweep, next?.InsertionOrdinal, next?.Id);
    }

    private Task<PinSweep?> ReadSweepAsync(PersistenceScope scope, CancellationToken token) =>
        ReadSweepCommandAsync(scope, """
            SELECT json_build_object('ScopeKey',"ScopeKey",'Pass',"Pass",'Through',"Through",
                'AfterOrdinal',"AfterOrdinal",'AfterId',"AfterId")::text
            FROM "RuntimeKernelExecutablePinBucketSweeps" WHERE "ScopeKeyHash" = @hash
            """, token);

    private Task<PinSweep?> OpenSweepAsync(PersistenceScope scope, CancellationToken token)
    {
        var quote = context.GetService<ISqlGenerationHelper>();
        var legacy = context.Model.FindEntityType(typeof(RuntimeKernelExecutablePinScanEntity))!;
        var legacyTable = quote.DelimitIdentifier(legacy.GetTableName()!, legacy.GetSchema());
        // Read all committed tails in one PostgreSQL snapshot. In-flight allocations are beyond that bucket's bound.
        return ReadSweepCommandAsync(scope, $$"""
            WITH bounds AS (
                SELECT ARRAY(SELECT CASE WHEN n = 0 THEN COALESCE((SELECT l."LastOrdinal"
                    FROM {{legacyTable}} l WHERE l."ScopeKeyHash" = @hash AND l."ScopeKey" = @scope), 0)
                    ELSE COALESCE(b."Tail", 0) END
                    FROM generate_series(0, {{BucketCount}}) n
                    LEFT JOIN "RuntimeKernelExecutablePinBuckets" b ON b."ScopeKeyHash" = @hash AND b."Bucket" = n
                        AND b."ScopeKey" = @scope
                    ORDER BY n) AS tails
            ), opened AS (
                INSERT INTO "RuntimeKernelExecutablePinBucketSweeps" AS current ("ScopeKeyHash", "ScopeKey", "Pass", "Through", "AfterOrdinal", "AfterId")
                SELECT @hash, @scope, pg_catalog.gen_random_uuid(), bounds.tails, 0, NULL FROM bounds
                ON CONFLICT ("ScopeKeyHash") DO UPDATE SET "Pass" = excluded."Pass", "Through" = excluded."Through",
                    "AfterOrdinal" = 0, "AfterId" = NULL
                WHERE current."ScopeKey" = excluded."ScopeKey" AND current."Pass" IS NULL
                RETURNING *
            )
            SELECT json_build_object('ScopeKey',"ScopeKey",'Pass',"Pass",'Through',"Through",
                'AfterOrdinal',"AfterOrdinal",'AfterId',"AfterId")::text FROM opened
            """, token);
    }

    private async Task<PinSweep?> ReadSweepCommandAsync(PersistenceScope scope, string sql, CancellationToken token)
    {
        await context.Database.OpenConnectionAsync(token);
        try
        {
            await using var command = CreateSweepCommand(scope, sql);
            var raw = await command.ExecuteScalarAsync(token);
            if (raw is null) return null;
            var sweep = JsonSerializer.Deserialize<PinSweep>((string)raw);
            if (sweep?.ScopeKey != Encode(scope.Value)) throw InvalidScan();
            return sweep;
        }
        finally { await context.Database.CloseConnectionAsync(); }
    }

    private async ValueTask<bool> AdvanceBucketPageAsync(PersistenceScope scope, BucketPage page,
        CancellationToken token)
    {
        await context.Database.OpenConnectionAsync(token);
        try
        {
            await using var command = CreateSweepCommand(scope, """
                UPDATE "RuntimeKernelExecutablePinBucketSweeps" SET
                    "Pass" = CASE WHEN @done THEN NULL ELSE "Pass" END,
                    "Through" = CASE WHEN @done THEN NULL ELSE "Through" END,
                    "AfterOrdinal" = @next_ordinal, "AfterId" = NULLIF(@next_id, '')
                WHERE "ScopeKeyHash" = @hash AND "ScopeKey" = @scope AND "Pass" = @pass
                    AND "AfterOrdinal" = @after_ordinal AND "AfterId" IS NOT DISTINCT FROM NULLIF(@after_id,'')
                """);
            AddPinParameter(command, "done", page.NextId is null);
            AddPinParameter(command, "next_ordinal", page.NextOrdinal ?? 0);
            AddPinParameter(command, "next_id", page.NextId ?? "");
            AddPinParameter(command, "pass", page.Sweep.Pass!.Value);
            AddPinParameter(command, "after_ordinal", page.Sweep.AfterOrdinal);
            AddPinParameter(command, "after_id", page.Sweep.AfterId ?? "");
            return await command.ExecuteNonQueryAsync(token) == 1;
        }
        finally { await context.Database.CloseConnectionAsync(); }
    }

    private DbCommand CreateSweepCommand(PersistenceScope scope, string sql)
    {
        var command = context.Database.GetDbConnection().CreateCommand();
        command.Transaction = context.Database.CurrentTransaction?.GetDbTransaction();
        if (context.Database.GetCommandTimeout() is { } timeout) command.CommandTimeout = timeout;
        command.CommandText = sql;
        AddPinParameter(command, "hash", Hash(scope.Value));
        AddPinParameter(command, "scope", Encode(scope.Value));
        return command;
    }

    private static void AddPinParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private sealed record PinSweep(string ScopeKey, Guid? Pass, long[]? Through, long AfterOrdinal, string? AfterId);

    private sealed record BucketPage(PersistenceScope Scope, IReadOnlyList<RuntimeKernelExecutablePin> Items,
        PinSweep Sweep, long? NextOrdinal, string? NextId) : IRuntimeKernelExecutablePinScanPage
    {
        public bool HasMore => NextId is not null;
    }
}
