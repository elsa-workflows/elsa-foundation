using Elsa.Activities;
using Microsoft.Data.Sqlite;

namespace Manufacturer;

// The application supplies the inventory service. Neither activity depends on the scripting API.
public sealed class Inventory(long frames = 40, long motors = 12)
{
    public long Available(string part) => part switch { "frame" => frames, "motor" => motors, _ => 0 };
}

[Activity("Plant.StockOnHand"), Elsa.Activities.Version("1.0.0"), EffectFree]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe), ActivityOutcome("Done")]
[ActivityPalette(Description = "Read the number of unallocated parts in the plant warehouse.")]
public sealed class StockOnHand(Inventory stock) : Activity<long>
{
    [ActivityInput, Required] public string Part { get; set; } = "";
    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        new(Complete(stock.Available(Part)));
}

[Activity("Plant.PlaceOrder"), Elsa.Activities.Version("1.0.0")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe), ActivityOutcome("Done")]
[ActivityPalette(Description = "Request a production slot from the simulated supplier.")]
public sealed class PlaceOrder(Supplier supplier) : Activity<bool>
{
    [ActivityInput, Required] public string Order { get; set; } = "";
    [ActivityInput, Required] public long Units { get; set; }
    [ActivityInput, Required] public string Supplier { get; set; } = "";

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        new(Complete(supplier.Request(context.RunId, context.EffectKey, Order, Units, Supplier)));
}

// The first logical attempt is busy. Replays return the original receipt. Each new order is a separate run.
public sealed class Supplier(string file)
{
    public bool Request(string run, string effect, string order, long units, string supplier)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file }.ToString());
        db.Open();
        using var transaction = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS requests (
                run TEXT, effect TEXT, order_id TEXT, units INTEGER, supplier TEXT, accepted INTEGER,
                PRIMARY KEY (run, effect));
            INSERT INTO requests SELECT $run, $effect, $order, $units, $supplier,
                ($order <> 'outage' AND EXISTS(SELECT 1 FROM requests WHERE run = $run))
                WHERE NOT EXISTS (SELECT 1 FROM requests WHERE run = $run AND effect = $effect);
            SELECT accepted FROM requests WHERE run = $run AND effect = $effect;
            """;
        cmd.Parameters.AddWithValue("$run", run);
        cmd.Parameters.AddWithValue("$effect", effect);
        cmd.Parameters.AddWithValue("$order", order);
        cmd.Parameters.AddWithValue("$units", units);
        cmd.Parameters.AddWithValue("$supplier", supplier);
        var accepted = Convert.ToInt64(cmd.ExecuteScalar()) == 1;
        transaction.Commit();
        return accepted;
    }
}
