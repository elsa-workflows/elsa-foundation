using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using ElsaScript.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace ElsaScript.Remote;

internal sealed record StartRequest(string Definition, JsonObject Inputs, string Key);
internal sealed record StartReceipt(string Run, string Artifact, string Key, bool Replayed);

// Single server owner. Reserve the publication before dispatch. The kernel receipt covers a crash
// between admission and recording the run ID. Completed mappings survive receipt expiry.
internal sealed class StartJournal(string path)
{
    private static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public async Task<StartReceipt> StartAsync(IServiceProvider services, ScriptDirectory scripts,
        string subject, StartRequest request, CancellationToken token)
    {
        if (request.Key is not { Length: >= 1 and <= 128 } || request.Key.Any(c => c is < '!' or > '~') ||
            request.Inputs == null || string.IsNullOrWhiteSpace(request.Definition))
            throw new ArgumentException("Supply a definition, inputs and a key of 1–128 visible ASCII characters.");
        var operation = Digest(JsonSerializer.Serialize(new[] { subject, request.Key }));
        var fingerprint = Digest(JsonSerializer.Serialize(new { request.Definition, request.Inputs }));
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        db.Open();
        using var sql = db.CreateCommand();
        sql.CommandText = """
            CREATE TABLE IF NOT EXISTS starts (
                operation TEXT PRIMARY KEY, fingerprint TEXT NOT NULL, artifact TEXT NOT NULL,
                reserved INTEGER NOT NULL, run TEXT UNIQUE);
            SELECT fingerprint, artifact, reserved, run FROM starts WHERE operation = $operation;
            """;
        sql.Parameters.AddWithValue("$operation", operation);
        string? pending = null;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using (var row = sql.ExecuteReader())
        {
            if (row.Read())
            {
                if (row.GetString(0) != fingerprint)
                    throw new Conflict("This key was used with a different definition or inputs.");
                pending = row.GetString(1);
                if (!row.IsDBNull(3)) return new(row.GetString(3), pending, request.Key, true);
                // The embedded SQLite profile retains kernel receipts for an hour. Fail closed long before expiry.
                if (now - row.GetInt64(2) is < 0 or > 300)
                    throw new Conflict("Unconfirmed start. Inspect the host before resubmitting this order.");
            }
        }

        var contract = scripts.Contracts.SingleOrDefault(x => x.Id == request.Definition)
            ?? throw new ArgumentException("Unknown published workflow.");
        if (pending != null && pending != contract.ArtifactId)
            throw new Conflict("The selected publication changed during an unconfirmed start.");
        if (contract.Parameters.Length != request.Inputs.Count || !contract.Parameters.Zip(contract.Signature.Inputs)
            .All(p => request.Inputs.TryGetPropertyValue(p.First, out var value) && p.Second.Matches(value)))
            throw new ArgumentException("Arguments do not match the published workflow.");

        if (pending == null)
        {
            sql.CommandText = "INSERT INTO starts VALUES ($operation, $fingerprint, $artifact, $now, NULL)";
            sql.Parameters.AddWithValue("$fingerprint", fingerprint);
            sql.Parameters.AddWithValue("$artifact", contract.ArtifactId);
            sql.Parameters.AddWithValue("$now", now);
            sql.ExecuteNonQuery();
        }

        var result = await services.GetRequiredService<IWorkflowStartDispatcher>().DispatchAsync(
            new(contract.ArtifactId, subject, idempotencyKey: "elsascript/" + operation,
                inputs: new Dictionary<string, object?> { ["arguments"] = JsonSerializer.SerializeToElement(request.Inputs) },
                runKind: WorkflowRunKind.PublishedRun,
                provenanceRequirement: WorkflowExecutableProvenanceRequirement.RequireLiveReference), cancellationToken: token);
        var status = result.CommandDispatch.Status;
        if (status is not (WorkflowExecutionCommandDispatchStatus.Accepted or WorkflowExecutionCommandDispatchStatus.Duplicate
            or WorkflowExecutionCommandDispatchStatus.AcceptedButFaulted))
            throw new Conflict($"Start {status}. Retry with the same key.");
        sql.CommandText = "UPDATE starts SET run = $run WHERE operation = $operation AND run IS NULL";
        sql.Parameters.AddWithValue("$run", result.WorkflowExecutionId);
        if (sql.ExecuteNonQuery() != 1) throw new Conflict("Refresh this start with the same key.");
        return new(result.WorkflowExecutionId, contract.ArtifactId, request.Key, status == WorkflowExecutionCommandDispatchStatus.Duplicate);
    }
}

internal sealed class Conflict(string message) : Exception(message);
