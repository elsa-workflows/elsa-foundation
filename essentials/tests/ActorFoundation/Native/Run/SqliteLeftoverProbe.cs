using System.Data.Common;
using System.Diagnostics;
using Kernel.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Kernel.Native.Run;

/// <summary>
/// Plants one leftover per commit in front of the statement that rereads a run before it ends or retires, inside the engine's own
/// transaction. SQLite has one writer, so no other owner can get between the engine's first read and this statement. A refused
/// commit rolls the leftover back with everything else, and the owner reads the command again.
/// </summary>
internal sealed class SqliteLeftoverProbe : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
{
    /// <summary>What a run cannot have when it ends or retires.</summary>
    internal static readonly string[] Leftovers =
    [
        """UPDATE "Instances" SET "Jobs" = '[]' WHERE "Id" = $actor""",
        """UPDATE "Instances" SET "Children" = '[]' WHERE "Id" = $actor""",
        """UPDATE "Instances" SET "CustomHandles" = '[]' WHERE "Id" = $actor""",
        """INSERT INTO "Subscriptions" ("Key", "Instance", "Wait", "Partition") VALUES ('leftover', $actor, 'wait', 0)"""
    ];

    private readonly List<IDisposable> _listeners = [];
    private readonly IDisposable _all;
    private readonly string _actor;
    private readonly string _statement;
    private int _reads;

    internal SqliteLeftoverProbe(string actor, string statement)
    {
        (_actor, _statement) = (actor, statement);
        _all = DiagnosticListener.AllListeners.Subscribe(this);
    }

    /// <summary>How often the engine reread the run: once for each refused leftover, and once for the commit that landed.</summary>
    internal int Reads => Volatile.Read(ref _reads);

    public void OnNext(DiagnosticListener listener)
    {
        if (listener.Name != "Microsoft.EntityFrameworkCore") return;
        lock (_listeners) _listeners.Add(listener.Subscribe(this, name => name == RelationalEventId.CommandExecuting.Name));
    }

    public void OnNext(KeyValuePair<string, object?> entry)
    {
        if (entry.Value is not CommandEventData { Context: KernelDb, Command: { Transaction: not null } command } ||
            !command.CommandText.Contains(_statement, StringComparison.Ordinal) ||
            !command.Parameters.Cast<DbParameter>().Any(parameter => Equals(parameter.Value, _actor))) return;
        var read = Interlocked.Increment(ref _reads);
        if (read > Leftovers.Length) return;

        using var plant = command.Connection!.CreateCommand();
        plant.Transaction = command.Transaction;
        plant.CommandText = Leftovers[read - 1];
        var parameter = plant.CreateParameter();
        (parameter.ParameterName, parameter.Value) = ("$actor", _actor);
        plant.Parameters.Add(parameter);
        if (plant.ExecuteNonQuery() != 1) throw new InvalidOperationException("The fixture could not leave a row behind.");
    }

    public void OnError(Exception error) { }
    public void OnCompleted() { }

    public void Dispose()
    {
        _all.Dispose();
        lock (_listeners) foreach (var listener in _listeners) listener.Dispose();
    }
}
