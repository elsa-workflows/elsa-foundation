namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

// PostgreSQL only. A pinned operation at READ COMMITTED holds the shared form of one transaction-level advisory lock,
// keyed from the marker table, from its first statement to its end. Unlike a row lock it costs no transaction id and
// no WAL record. An operation at REPEATABLE READ or SERIALIZABLE locks the marker row instead, because the statement
// that would take the advisory lock fixes its snapshot.
//
// A migration that changes the marker while hosts run must take the exclusive form (pg_advisory_xact_lock with the same
// key) and lock the marker row FOR UPDATE. The key is the marker table's OID, so two stores in one database have two locks.
// The class is apart from the lock that prepares a new store (48602345).
internal static class StoreFormatLock
{
    // Returns the OID the lock was keyed from. The marker read that follows must come from that table.
    internal const string SharedSql = """
        SELECT marker.oid, pg_catalog.pg_advisory_xact_lock_shared(48602346, (marker.oid::bigint - 2147483648)::integer)
        FROM pg_catalog.pg_class marker WHERE marker.oid = pg_catalog.to_regclass('"elsa_engine_store_version"')
        """;
}
