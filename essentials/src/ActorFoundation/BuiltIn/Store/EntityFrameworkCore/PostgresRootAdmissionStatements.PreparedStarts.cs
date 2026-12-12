using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Kernel.EntityFramework.PostgresRootAdmission;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmissionStatements
{
    private const string PreparedStartRelations = """
        ('"FoundationPreparedRootStarts"'), ('"FoundationRootIssuer"'), ('"Partitions"'),
        ('"FoundationRootBirths"'), ('"Instances"'), ('"Journal"'), ('"Messages"')
        """;

    private sealed record PreparedStartCatalog(bool SourceReady, long? Table);

    internal static async Task<(PinnedRootSource Pin, PreparedStartSource Source)> PinPreparedStartSourceAsync(KernelDb db,
        bool loadIssuer, CancellationToken token)
    {
        RequirePreparedStartProfile(db);
        return await PinProfiledPreparedStartSourceAsync(db, loadIssuer, token);
    }

    internal static void RequirePreparedStartProfile(KernelDb db)
    {
        if (!db.UsesRootReplyProtocol || !db.UsesRootPreparedStarts)
            throw new NotSupportedException("Held root protection requires an installed prepared-start profile.");
    }

    // The pin for a caller that has already required the prepared-start profile.
    internal static async Task<(PinnedRootSource Pin, PreparedStartSource Source)> PinProfiledPreparedStartSourceAsync(KernelDb db,
        bool loadIssuer, CancellationToken token)
    {
        var pin = await PinRootNamespaceAsync(db, loadIssuer, token)
            ?? throw new StoreFormatException("Held root protection requires a pinned PostgreSQL root store.");
        try
        {
            await db.Database.ExecuteSqlRawAsync("""LOCK TABLE ONLY "FoundationPreparedRootStarts" IN ACCESS SHARE MODE""", token);
            var catalog = await db.Database.SqlQuery<PreparedStartCatalog>(WithAdmissionSource($"""
                WITH source AS MATERIALIZED (/*prepared-start-source*/)
                SELECT source."SourceReady", pg_catalog.to_regclass('"FoundationPreparedRootStarts"')::oid::bigint AS "Table" FROM source
                """, pin, RootPreparedStarts.Source, 7, PreparedStartRelations)).SingleAsync(token);
            if (!catalog.SourceReady || catalog.Table is not { } table)
                throw new StoreFormatException("The PostgreSQL held root preparation table changed its physical source.");
            return (pin, new(pin.Marker, pin.Namespace, table));
        }
        catch (PostgresException error) when (IsUnavailableSelectedSchema(error))
        {
            throw new StoreFormatException("The PostgreSQL held root preparation table is unreadable.", error);
        }
    }

    internal static async Task<(byte[] Key, (uint Marker, uint Namespace, long Table) Physical,
        Func<FormattableString, FormattableString> BindSource)> PinInlineRootPreparationAsync(KernelDb db, CancellationToken token)
    {
        var (pin, source) = await PinPreparedStartSourceAsync(db, loadIssuer: true, token);
        var issuer = pin.Issuer ?? throw new StoreFormatException(RootIssuerMissing);
        FormattableString Bind(FormattableString query) => BindPreparedStart(query, pin, source.Table, deadline: null, includesReceipts: true);
        var keys = await db.Database.SqlQuery<byte[]>(Bind($"""
            WITH source AS MATERIALIZED (/*prepared-start-source*/)
            SELECT issuer."Key" AS "Value" FROM ONLY "FoundationRootIssuer" issuer, source
            WHERE issuer."Singleton" AND source."SourceReady" FOR SHARE OF issuer
            """)).ToListAsync(token);
        if (keys is not [var key] || !key.AsSpan().SequenceEqual(issuer.Key))
            throw new StoreFormatException("The PostgreSQL inline issuer no longer matches its pinned source.");
        return (key, (source.Marker, source.Namespace, source.Table), Bind);
    }

    internal static FormattableString BindPreparedStart(FormattableString query, PinnedRootSource pin, long table, long? deadline,
        bool includesReceipts = false)
    {
        const string physical = "/*prepared-physical-source*/";
        var guard = $$"""
            SELECT source."SourceReady"
                AND pg_catalog.to_regclass('"FoundationPreparedRootStarts"')::oid::bigint = {{{query.ArgumentCount}}}
                AND ({{{query.ArgumentCount + 1}}}::bigint IS NULL OR
                    floor(extract(epoch from clock_timestamp()) * 1000)::bigint < {{{query.ArgumentCount + 1}}}) AS "SourceReady"
            FROM ({{physical}}) source
            """;
        var bound = FormattableStringFactory.Create(query.Format.Replace(RootPreparedStarts.Source, guard, StringComparison.Ordinal),
            [.. query.GetArguments(), table, deadline!]);
        return WithAdmissionSource(bound, pin, physical, includesReceipts ? 8 : 7,
            includesReceipts ? PreparedStartRelations + """, ('"FoundationRootReceipts"')""" : PreparedStartRelations);
    }

    internal override async Task<(RootSource Pin, PreparedStartSource Source)> PinPreparedStartsAsync(KernelDb db, bool loadIssuer,
        CancellationToken token) => await PinPreparedStartSourceAsync(db, loadIssuer, token);

    internal override FormattableString BindPreparedStartSource(FormattableString query, RootSource pin, PreparedStartSource source,
        long? deadline) => BindPreparedStart(query, Pin(pin)!, source.Table, deadline);
}
