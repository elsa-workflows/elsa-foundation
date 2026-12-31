using System.Text.Json;
using ElsaScript.Hosting;
using Microsoft.Data.Sqlite;

namespace ElsaScript.Remote;

internal sealed record Proposal(string Author, DateTimeOffset Created, string Definition, string Entry,
    string? BaseArtifact, string? BaseVersion, string? OriginalSource, string Source, string Artifact, string Version,
    string BundleDigest, JsonElement Comparison);

internal sealed record ReleaseReceipt(string Proposal, string Definition, string Author, string Publisher,
    string? Previous, string Artifact, string Version, DateTimeOffset RequestedAt, string State);

// The application is the only writer. Journal the intent before activation in Elsa's own store.
// Recover an interrupted final acknowledgement by observing the active artifact under the same gate.
internal sealed class ProposalStore
{
    private readonly string connection;

    public ProposalStore(string path)
    {
        connection = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
        using var db = Open();
        using var sql = db.CreateCommand();
        sql.CommandText = """
            CREATE TABLE IF NOT EXISTS proposals(id TEXT PRIMARY KEY, metadata BLOB NOT NULL, bundle BLOB NOT NULL);
            CREATE TABLE IF NOT EXISTS releases(proposal TEXT PRIMARY KEY, definition TEXT NOT NULL, artifact TEXT NOT NULL,
                publisher TEXT NOT NULL, requested TEXT NOT NULL, confirmed INTEGER NOT NULL DEFAULT 0);
            """;
        sql.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connection);
        db.Open();
        return db;
    }

    public string Save(Proposal proposal, byte[] bundle)
    {
        var metadata = JsonSerializer.SerializeToUtf8Bytes(proposal);
        var id = WorkflowBundle.Digest(metadata);
        using var db = Open();
        using var sql = db.CreateCommand();
        sql.CommandText = "INSERT INTO proposals VALUES ($id, $metadata, $bundle)";
        sql.Parameters.AddWithValue("$id", id);
        sql.Parameters.AddWithValue("$metadata", metadata);
        sql.Parameters.AddWithValue("$bundle", bundle);
        sql.ExecuteNonQuery();
        return id;
    }

    public (string Id, Proposal Proposal, WorkflowBundle Bundle) Read(string prefix)
    {
        if (prefix is not { Length: >= 8 and <= 64 } || !prefix.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Supply at least eight hexadecimal characters of the proposal ID.");
        using var db = Open();
        using var sql = db.CreateCommand();
        sql.CommandText = "SELECT id,metadata,bundle FROM proposals WHERE id LIKE $prefix LIMIT 2";
        sql.Parameters.AddWithValue("$prefix", prefix + "%");
        using var reader = sql.ExecuteReader();
        if (!reader.Read()) throw new ArgumentException("Unknown proposal.");
        var id = reader.GetString(0);
        var bytes = (byte[])reader[1];
        var bundle = (byte[])reader[2];
        if (reader.Read()) throw new Conflict("Ambiguous proposal ID.");
        if (WorkflowBundle.Digest(bytes) != id) throw new Conflict("Proposal content changed.");
        var proposal = JsonSerializer.Deserialize<Proposal>(bytes)!;
        return (id, proposal, WorkflowBundle.Decode(bundle, proposal.BundleDigest));
    }

    public void Begin(string id, Proposal proposal, string publisher)
    {
        using var db = Open();
        using var sql = db.CreateCommand();
        sql.CommandText = """
            INSERT INTO releases(proposal,definition,artifact,publisher,requested)
            VALUES($id,$definition,$artifact,$publisher,$now)
            ON CONFLICT(proposal) DO UPDATE SET publisher=excluded.publisher, requested=excluded.requested
            WHERE confirmed=0;
            """;
        sql.Parameters.AddWithValue("$id", id);
        sql.Parameters.AddWithValue("$definition", proposal.Definition);
        sql.Parameters.AddWithValue("$artifact", proposal.Artifact);
        sql.Parameters.AddWithValue("$publisher", publisher);
        sql.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        sql.ExecuteNonQuery();
    }

    public void Confirm(string id)
    {
        using var db = Open();
        using var sql = db.CreateCommand();
        sql.CommandText = "UPDATE releases SET confirmed=1 WHERE proposal=$id";
        sql.Parameters.AddWithValue("$id", id);
        sql.ExecuteNonQuery();
    }

    public ReleaseReceipt[] Audit(WorkflowContract[] active)
    {
        using var db = Open();
        using var sql = db.CreateCommand();
        using var transaction = db.BeginTransaction();
        sql.Transaction = transaction;
        foreach (var item in active)
        {
            sql.CommandText = "UPDATE releases SET confirmed=1 WHERE confirmed=0 AND definition=$id AND artifact=$artifact";
            sql.Parameters.AddWithValue("$id", item.Id);
            sql.Parameters.AddWithValue("$artifact", item.ArtifactId);
            sql.ExecuteNonQuery();
            sql.Parameters.Clear();
        }
        transaction.Commit();
        sql.Transaction = null;
        sql.CommandText = """
            SELECT proposal,metadata,publisher,requested,confirmed FROM releases
            JOIN proposals ON proposals.id = releases.proposal ORDER BY releases.rowid DESC
            """;
        using var reader = sql.ExecuteReader();
        var result = new List<ReleaseReceipt>();
        while (reader.Read())
        {
            var p = JsonSerializer.Deserialize<Proposal>((byte[])reader[1])!;
            result.Add(new(reader.GetString(0), p.Definition, p.Author, reader.GetString(2), p.BaseArtifact,
                p.Artifact, p.Version, reader.GetDateTimeOffset(3), reader.GetBoolean(4) ? "published" : "unconfirmed"));
        }
        return result.ToArray();
    }
}
