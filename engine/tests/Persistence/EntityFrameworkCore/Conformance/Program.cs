using Elsa.Workflows.Engine.Persistence.Conformance;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

// The rules that every store must follow, on the store of a host, and what only this store promises.
//   sqlite [flags] <command>
//   postgresql|sqlserver|mysql <connection without a database> [flags] <command>
// Every case gets a database of its own. Commands: those of Cli.cs and the ones below.
// --checked-fence: a commit waits until the fence holds before it sends its rows, instead of sending them with the fence.
// --m5: the mutation that lets a definite error beat a fence that did not match.
// --fence-ignores-count: the mutation that lets the fence pass whatever it matched; semantic-broken must fail with it.

const string Usage = "commit-group | sqlite [flags] <command> | postgresql|sqlserver|mysql <connection> [flags] <command>";
string[] flags = ["--checked-fence", "--m5", "--fence-ignores-count"];
if (args is ["commit-group"]) return await CommitGroupChecks.RunAsync();
if (args is ["watchdog-worker", var engine, var waiting, var epoch, var position]) return await WatchdogChecks.RunWorkerAsync(engine, waiting, long.Parse(epoch), long.Parse(position));
var (server, rest) = args switch
{
    ["sqlite", .. var tail] => ((string?)null, tail),
    ["postgresql" or "sqlserver" or "mysql", var connection, .. var tail] => (connection, tail),
    _ => throw new ArgumentException(Usage)
};
var provider = new EfProvider(args[0], server, [.. rest.Intersect(flags)]);
var command = rest.Except(flags).ToArray();
switch (command)
{
    case ["commit-texts", .. var options]: return await CommitTextChecks.RunAsync(provider, options);
    case ["pooled-session"]: await provider.CheckPooledSessionAsync(); return 0;
    case ["stalled-take"]: await provider.CheckStalledTakeAsync(); return 0;
    case ["lease-cancellation"]: await provider.CheckLeaseCancellationAsync(); return 0;
    case ["node-formats"]: await provider.CheckNodeFormatsAsync(); return 0;
    case ["version-take"]: await provider.CheckTakeVersionsAsync(); return 0;
    case ["version-services"]: await provider.CheckServiceVersionsAsync(); return 0;
    case ["fence"]: await provider.CheckFenceAsync(); return 0;
    case ["lock-order", .. var mistake]: await provider.CheckLockOrderAsync(broken: mistake is ["broken"]); return 0;
    case ["node-leases", var overlap, .. var mistake]: await provider.CheckNodeLeasesAsync(overlap, broken: mistake is ["broken"]); return 0;
    case ["lock-timeout"]: await provider.CheckLockTimeoutAsync(); return 0;
    case ["watchdog", var stage]: await provider.CheckWatchdogAsync(stage); return 0;
    default: return await Cli.RunAsync(provider, command);
}
