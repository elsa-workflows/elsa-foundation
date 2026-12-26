using System.Data.Common;
using System.Diagnostics;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>
/// Plants one leftover per commit in front of the statement that holds a run before it is deleted, inside the engine's own
/// transaction. SQLite has one writer, so no other owner can get between the engine's first read and this statement. A refused
/// commit rolls the leftover back with everything else, and the owner reads the command again.
/// </summary>
internal sealed class SqliteLeftoverProbe : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
{
    /// <summary>What a run cannot have when it is deleted.</summary>
    internal static readonly string[] Leftovers =
    [
        """UPDATE "elsa_engine_actor" SET "Jobs" = '[]' WHERE "Id" = $actor""",
        """UPDATE "elsa_engine_actor" SET "Children" = '[]' WHERE "Id" = $actor""",
        """UPDATE "elsa_engine_actor" SET "CustomHandles" = '[]' WHERE "Id" = $actor""",
        """INSERT INTO "elsa_engine_subscription" ("Key", "Actor", "Wait", "Partition") VALUES ('leftover', $actor, 'wait', 0)"""
    ];

    /// <summary>What a running run cannot have either when it is ended and deleted in one step.</summary>
    internal static readonly string[] RunningLeftovers =
    [
        .. Leftovers,
        """UPDATE "elsa_engine_actor" SET "Parent" = 'leftover' WHERE "Id" = $actor""",
        """
        INSERT INTO "elsa_engine_message" ("Id", "InboxScope", "JobGeneration", "Seq", "Partition", "Target", "Kind", "Due", "Seen",
            "Attempts", "Trial", "Done")
        SELECT 'leftover', 0, 0, max("Seq") + 1, 0, $actor, 'leftover', 0, 0, 0, 0, 0 FROM "elsa_engine_message"
        """
    ];

    private readonly List<IDisposable> _listeners = [];
    private readonly IDisposable _all;
    private readonly string _actor;
    private readonly string[] _leftovers;
    private readonly AsyncLocal<bool> _ignores = new();
    private int _reads;
    private Exception? _failure;

    internal SqliteLeftoverProbe(string actor, string[]? leftovers = null)
    {
        (_actor, _leftovers) = (actor, leftovers ?? Leftovers);
        _all = DiagnosticListener.AllListeners.Subscribe(this);
    }

    /// <summary>How often the engine held the run: once for each refused leftover, and once for the commit that landed.</summary>
    internal int Reads => Volatile.Read(ref _failure) is { } failure
        ? throw new InvalidOperationException("The fixture could not leave a row behind.", failure)
        : Volatile.Read(ref _reads);

    /// <summary>Runs a request that holds the run as well, but does not delete it.</summary>
    internal async Task<T> IgnoreAsync<T>(Func<ValueTask<T>> request)
    {
        _ignores.Value = true;
        return await request();
    }

    public void OnNext(DiagnosticListener listener)
    {
        if (listener.Name != "Microsoft.EntityFrameworkCore") return;
        lock (_listeners) _listeners.Add(listener.Subscribe(this, name => name == RelationalEventId.CommandExecuting.Name));
    }

    public void OnNext(KeyValuePair<string, object?> entry)
    {
        if (_ignores.Value || entry.Value is not CommandEventData { Context: ActorFoundationDbContext, Command: { Transaction: not null } command } ||
            !command.CommandText.Contains("SELECT * FROM \"elsa_engine_actor\" WHERE \"Id\" =", StringComparison.Ordinal) ||
            !command.Parameters.Cast<DbParameter>().Any(parameter => Equals(parameter.Value, _actor))) return;
        var read = Interlocked.Increment(ref _reads);
        if (read > _leftovers.Length) return;

        using var plant = command.Connection!.CreateCommand();
        plant.Transaction = command.Transaction;
        plant.CommandText = _leftovers[read - 1];
        var parameter = plant.CreateParameter();
        (parameter.ParameterName, parameter.Value) = ("$actor", _actor);
        plant.Parameters.Add(parameter);
        // The engine retries after an error, which would look like a refusal. Keep it for the check.
        try
        {
            if (plant.ExecuteNonQuery() != 1) throw new InvalidOperationException($"No row changed: {plant.CommandText}");
        }
        catch (Exception error)
        {
            Volatile.Write(ref _failure, error);
            throw;
        }
    }

    public void OnError(Exception error) { }
    public void OnCompleted() { }

    public void Dispose()
    {
        _all.Dispose();
        lock (_listeners) foreach (var listener in _listeners) listener.Dispose();
    }
}
