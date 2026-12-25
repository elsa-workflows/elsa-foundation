using System.Text.Json;
using Elsa.Activities;
using Microsoft.Data.Sqlite;

namespace ElsaScript.Invoices;

public sealed record PlatformCheck(string Version, string Platform);

// A simulated platform farm. Timers belong to Elsa. The audit table deliberately records
// every callback (including duplicates) so the restart proof can detect repeated work.
[Activity("Releases.Qualify"), Elsa.Activities.Version("1.0.0"), WaitsOnTimerOnly]
[ActivityOutcome("Passed"), ActivityOutcome("Failed"), ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class Qualify(LocalStore store) : StatefulActivity<string, PlatformCheck, JsonElement?>
{
    [ActivityInput, Required] public string Version { get; set; } = "";
    [ActivityInput, Required] public string Platform { get; set; } = "";

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, JsonElement? start)
    {
        var check = new PlatformCheck(Version, Platform);
        store.Record(context, check, "started");
        var seconds = Platform switch { "Linux" => 15, "Windows" => 2, _ => 5 };
        return new(Suspend(check, Wait.For(TimeSpan.FromSeconds(seconds))));
    }

    protected override ValueTask<ActivityTransition> ResumeAsync(ActivityExecutionContext context, PlatformCheck state, JsonElement? payload)
    {
        var failed = state.Version == "FAIL" && state.Platform != "Linux";
        store.Record(context, state, failed ? "failed" : "passed");
        return new(Complete(state.Platform, failed ? "Failed" : "Passed"));
    }

    protected override ValueTask<ActivityTransition?> OnCancelled(ActivityExecutionContext context, PlatformCheck state)
    {
        store.Record(context, state, "cancelled");
        return new((ActivityTransition?)null);
    }
}

public sealed record LocalStore(string Directory)
{
    internal void Record(ActivityExecutionContext context, PlatformCheck check, string phase)
    {
        var path = Path.Join(Directory, "checks.db");
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS checks(run TEXT, version TEXT, platform TEXT, phase TEXT, process INTEGER);
            INSERT INTO checks VALUES($run, $version, $platform, $phase, $process);
            """;
        cmd.Parameters.AddWithValue("$run", context.RunId);
        cmd.Parameters.AddWithValue("$version", check.Version);
        cmd.Parameters.AddWithValue("$platform", check.Platform);
        cmd.Parameters.AddWithValue("$phase", phase);
        cmd.Parameters.AddWithValue("$process", Environment.ProcessId);
        cmd.ExecuteNonQuery();
    }
}
