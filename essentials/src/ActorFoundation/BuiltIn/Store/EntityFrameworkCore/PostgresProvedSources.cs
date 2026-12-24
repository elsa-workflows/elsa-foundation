using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Kernel.EntityFramework;

// The catalog proof of a pinned PostgreSQL source (table locks, lineage, sequenced journal, Playback, indexes, foreign
// keys, trigger bodies) proves facts that change only through DDL. A process takes it once and keeps the result here,
// per data source and store profile. A pinned transaction then reads the marker, its table and schema OIDs and the
// format generation, and compares them with the proved values.
//
// The proof is taken again: by the first pinned transaction of a process; by every node heartbeat and take; by a
// transaction whose marker OID, schema OID or generation differs from the proved values; by the next transaction after a
// SQLSTATE class 42 error on a kernel command; and by a transaction that finds the proof older than MaxAge, which covers
// a host without a node lease. A proof that fails is forgotten, so every later transaction proves and is refused.
//
// Only a transaction that holds the advisory format lock relies on a kept proof (READ COMMITTED on a profile with a
// separate format lock). Its marker read has a snapshot taken after the lock wait, so the generation it compares is the
// one an installer or a migration committed. Any other pinned transaction locks the marker rows in the statement that
// reads them, can read a generation from before its wait, and therefore proves every time, as before. What it proves
// is for itself only and is not kept: at REPEATABLE READ its proof reads the catalog at a snapshot from before its
// table locks were taken.
//
// What this gives up, by owner decision (1 December 2026): a trigger disabled, an index dropped, a function body
// replaced or a source table other than the marker swapped by DDL outside the migrator is found by the next proof or by
// the first error it causes, where it was refused by the next transaction. A migration and the installers hold the
// exclusive format lock and increment the generation, so their changes are found by the next transaction.
internal static class PostgresProvedSources
{
    internal sealed class Proof(uint marker, uint schema, int generation, long generalAt, long journalAt)
    {
        internal uint Marker => marker;
        internal uint Schema => schema;
        internal int Generation => generation;
        // Stopwatch timestamps; 0 when that form has not been proved.
        internal long GeneralAt => generalAt;
        internal long JournalAt => journalAt;
        internal int Refreshing;
    }

    private static readonly ConcurrentDictionary<(string Source, StoreFormat Format, RootCapabilities Capabilities), Proof> Proofs = new();
    // Counts every Forget. A proof that was being taken while something was forgotten is not recorded: its facts may be
    // from before the change that the other transaction ran into. Recording and forgetting exclude each other, so a
    // proof cannot pass that test and then be put back after the entry was removed.
    private static long _forgotten;
    private static readonly object Publication = new();

    internal static long Forgotten => Interlocked.Read(ref _forgotten);

    // Stopwatch time. A check replaces it to hold the age of a proof still.
    internal static Func<long> Timestamp { get; set; } = Stopwatch.GetTimestamp;

    // The default heartbeat cadence. A host that sends heartbeats proves at each of them as well.
    internal static TimeSpan MaxAge { get; set; } = TimeSpan.FromSeconds(1);

    private static (string Source, StoreFormat Format, RootCapabilities Capabilities)? Key(KernelDb db) =>
        db.Database.GetConnectionString() is { Length: > 0 } source ? (source, db.RequiredFormat, db.Capabilities) : null;

    // The proof this transaction may rely on, or null when it has to prove. The journal form includes the general one.
    internal static Proof? Trusted(KernelDb db, bool journal)
    {
        if (Key(db) is not { } key || !Proofs.TryGetValue(key, out var proof)) return null;
        var at = journal ? proof.JournalAt : proof.GeneralAt;
        if (at == 0) return null;
        var age = Stopwatch.GetElapsedTime(at, Timestamp());
        if (age <= MaxAge) return proof;
        // Aged out. One transaction proves again and the others go on meanwhile; when that one has not succeeded by
        // twice the age, every transaction proves.
        if (age > MaxAge + MaxAge) return null;
        return Interlocked.CompareExchange(ref proof.Refreshing, 1, 0) == 0 ? null : proof;
    }

    // "forgottenBefore" is Forgotten as read before the proof was sent.
    internal static void Record(KernelDb db, uint marker, uint schema, int generation, bool journal, long forgottenBefore)
    {
        if (Key(db) is not { } key) return;
        lock (Publication)
        {
            if (forgottenBefore != Interlocked.Read(ref _forgotten)) return;
            var now = Timestamp();
            Proofs.AddOrUpdate(key, _ => new(marker, schema, generation, now, journal ? now : 0), (_, old) =>
                new(marker, schema, generation, now, journal ? now
                    : old.Marker == marker && old.Schema == schema && old.Generation == generation ? old.JournalAt : 0));
        }
    }

    internal static void Forget(KernelDb db)
    {
        var key = Key(db);
        lock (Publication)
        {
            Interlocked.Increment(ref _forgotten);
            if (key is { } known) Proofs.TryRemove(known, out _);
        }
    }

    // Every profile of that data source.
    internal static void Forget(string? source)
    {
        lock (Publication)
        {
            Interlocked.Increment(ref _forgotten);
            if (string.IsNullOrEmpty(source)) return;
            foreach (var key in Proofs.Keys)
                if (string.Equals(key.Source, source, StringComparison.Ordinal)) Proofs.TryRemove(key, out _);
        }
    }

    internal static void ForgetAll()
    {
        lock (Publication)
        {
            Interlocked.Increment(ref _forgotten);
            Proofs.Clear();
        }
    }

    // SQLSTATE class 42 (undefined or duplicate object, syntax, wrong object type) apart from a missing privilege, and
    // a schema that does not exist.
    internal static bool ShapeError(Exception? error) =>
        error is PostgresException { SqlState: ['4', '2', ..] and not PostgresErrorCodes.InsufficientPrivilege }
            or PostgresException { SqlState: PostgresErrorCodes.InvalidSchemaName };

    // An undefined table, column or function, or another class 42 error, on a command that EF sends for a kernel context.
    internal sealed class Invalidator : DbCommandInterceptor
    {
        internal static readonly Invalidator Instance = new();

        public override void CommandFailed(DbCommand command, CommandErrorEventData eventData) => Observe(eventData);

        public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            Observe(eventData);
            return Task.CompletedTask;
        }

        private static void Observe(CommandErrorEventData data)
        {
            if (ShapeError(data.Exception) && data.Context is KernelDb db) Forget(db.Database.GetConnectionString());
        }
    }
}
