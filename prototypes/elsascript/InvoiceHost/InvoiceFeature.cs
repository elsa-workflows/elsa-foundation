using CShells.Features;
using Elsa.Activities;
using Elsa.Persistence.Core.Models;
using Elsa.UserTasks;
using Elsa.Workflows.Runtime.Core.UserTasks;
using ElsaScript.Hosting;
using Example.Resilience;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace ElsaScript.Invoices;

[ShellFeature("InvoiceScripts", DependsOn = ["UserTasksRuntime"])]
public sealed class InvoiceFeature : IShellFeature
{
    public LocalCancellation Cancellation { get; set; } = null!;
    public string Ledger { get; set; } = "";

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(new WorkflowExposure("default", _ => true));
        services.AddElsaScript(new(d => d.Type is
                "Releases.Qualify" or "Shipping.CalculateShippingCost" or "Shipping.SendInvoice" or "Fulfillment.LabelParcel" or CreateUserTask.ActivityType))
            .AddActivity<SendInvoice>().AddActivity<Qualify>()
            .AddScoped<Example.Shipping.RateTable>()
            .AddActivity<Example.Shipping.CalculateShippingCost>()
            .AddActivity<Example.Fulfillment.LabelParcel>()
            .AddActivity<Example.Fulfillment.InternalRate>();
        // Persist only the demo's display reference. Never expose the full argument object to history.
        services.AddSingleton<ScriptRunReference>((entry, args) =>
            entry == "Release" && args.TryGetProperty("version", out var version) &&
            version.ValueKind == System.Text.Json.JsonValueKind.String ? version.GetString() :
            entry == "DeliverInvoice" && args.TryGetProperty("invoice", out var invoice) &&
            invoice.ValueKind == System.Text.Json.JsonValueKind.Object && invoice.TryGetProperty("id", out var id) &&
            id.ValueKind == System.Text.Json.JsonValueKind.String ? id.GetString() : null);
        services.AddSingleton<ScriptStepLabel>((name, args) =>
            name == "qualify" && args["arg1"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var platform)
                ? platform : null);
        services.AddSingleton(Cancellation);
        services.AddSingleton(new LocalStore(Path.GetDirectoryName(Ledger)!));
        services.AddSingleton(new DeliveryLedger(Ledger));
        services.AddSingleton(new Route(new("Releases", "qualify", "1.0.0",
            new(new("String"), new Shape("String"), new Shape("String")),
            new(["version", "platform"], "Wait for a simulated platform qualification.", "Release demo"),
            Activity: "Releases.Qualify"), [new("Version", 0), new("Platform", 1)],
            Failure: new("Failed", "PlatformFailed", "The simulated platform check failed.")));
        services.AddScoped<IUserTaskAccess, LocalManager>();
        services.AddSingleton<IScriptExtension, Resilience>();
        services.AddSingleton<IScriptExtension, InvoiceTypes>();
        services.AddSingleton(new Route(new("HumanTasks", "requestApproval", "2.0.1",
            new(Shape.Record(new() { ["action"] = new("String") }),
                Shape.Record(new() { ["title"] = new("String"), ["assignee"] = new("String") })),
            new(["task"], "Wait for the assigned manager.", "Elsa.UserTasks"), Activity: CreateUserTask.ActivityType),
            [new("Title", 0, "title", Literal: true), new("AssigneeId", 0, "assignee", Literal: true)],
            new Dictionary<string, object> { ["Actions"] = new[] { "Approve", "Reject" } }));
        services.AddSingleton(new Route(new("Shipping", "sendInvoice", "1.0.0",
            new(new("Bool"), InvoiceTypes.Invoice), new(["invoice"], "Simulate delivery.", "InvoiceHost"),
            Activity: "Shipping.SendInvoice"), [new("InvoiceId", 0, "id")],
            Failure: new("Unavailable", "DeliveryUnavailable", "The simulated gateway declined this attempt.")));
    }
}

internal sealed class InvoiceTypes : IScriptExtension
{
    internal static readonly Shape Invoice = new("Invoice", Fields: new() { ["id"] = new("String") });
    public void Register(Catalog catalog) => catalog.Types.Add("Invoice", Invoice);
}

// A single trusted identity for this offline demo. No management or group privileges.
internal sealed class LocalManager : IUserTaskAccess
{
    public ValueTask<UserTaskActor> GetActorAsync(CancellationToken cancellationToken = default) =>
        new(new UserTaskActor(PersistenceScope.DefaultValue, "manager", new HashSet<string>(), true, true, false, false));
    public ValueTask AuthorizeAsync(UserTaskRecord task, string operation, CancellationToken cancellationToken = default) =>
        ValidateAssignmentAsync(task.TenantId, task.AssigneeId, task.GroupId, cancellationToken);
    public ValueTask ValidateAssignmentAsync(string tenantId, string? assigneeId, string? groupId, CancellationToken cancellationToken = default) =>
        tenantId == PersistenceScope.DefaultValue && assigneeId == "manager" && groupId == null
            ? ValueTask.CompletedTask : throw new UnauthorizedAccessException("Only local manager assignments are supported.");
}

[Activity("Shipping.SendInvoice"), Elsa.Activities.Version("1.0.0"), ActivityOutcome("Done"), ActivityOutcome("Unavailable")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class SendInvoice(DeliveryLedger ledger) : Activity<bool>
{
    [ActivityInput, Required] public string InvoiceId { get; set; } = "";
    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        new(InvoiceId == "INCIDENT" ? Fault("GatewayMisconfigured", "The gateway configuration is missing.")
            : ledger.Deliver(context.RunId, context.EffectKey, InvoiceId)
            ? Complete(true) : Complete(false, "Unavailable"));
}

// The simulated external system deduplicates replay of a single call, even across a process exit.
public sealed class DeliveryLedger(string path)
{
    public bool Deliver(string run, string key, string invoice)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        db.Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS attempts(run TEXT, effect TEXT, invoice TEXT, delivered INTEGER, PRIMARY KEY(run,effect));
            INSERT OR IGNORE INTO attempts SELECT $run, $key, $invoice,
                ($invoice <> 'OUTAGE' AND EXISTS(SELECT 1 FROM attempts WHERE run=$run));
            SELECT delivered FROM attempts WHERE run=$run AND effect=$key;
            """;
        cmd.Parameters.AddWithValue("$run", run);
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$invoice", invoice);
        var ok = Convert.ToInt64(cmd.ExecuteScalar()) == 1;
        tx.Commit();
        return ok;
    }
}
