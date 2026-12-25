using System.Text.Json.Serialization;
using CShells.Features;
using Elsa.Activities;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;

namespace Elsa.Workbench.ActivityDataSelectionProof;

// TEST ONLY. Explicit Workbench import; absent from standard builds.
// One real Customer object output, never a scalar ID substitute.
[Activity("Fixture.GetCustomer", Icon = "UserRound")]
[ActivityOutcome("Done")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class GetCustomer : Activity<CustomerResult>
{
    [ActivityInput(Key = "customerId", DefaultValue = "cust-1042", DefaultSyntax = "Literal")]
    public string CustomerId { get; set; } = "cust-1042";

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(Complete(new CustomerResult { Customer = new Customer { CustomerId = this.CustomerId } }));
}

public sealed record CustomerResult
{
    [Output(Key = "Customer", Path = "customer")]
    public Customer Customer { get; init; } = new();
}

public sealed record Customer
{
    public string CustomerId { get; init; } = "cust-1042";

    [JsonPropertyName("display_name")]
    public string DisplayName { get; init; } = "Deterministic customer";

    public string? Nickname { get; init; }
}

// TEST ONLY. A plain String producer that is not a trigger, so a copied whole-value reference can run in any
// position. It returns its authored Value unchanged as its one String Result.
[Activity("Fixture.EchoValue", Icon = "TextCursorInput")]
[ActivityOutcome("Done")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class EchoValue : Activity<EchoValueResult>
{
    [ActivityInput(Key = "Value")]
    public string Value { get; set; } = "";

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(Complete(new EchoValueResult(this.Value)));
}

public sealed record EchoValueResult([property: Output(Key = "Result", Path = "result")] string Result);

// TEST ONLY. A consumer whose one String result is its Text input. A composed run hands that result to a workflow output
// and reads the value the consumer received from the finished run, because the kernel host keeps no activity input values.
[Activity("Fixture.ObserveText", Icon = "Eye")]
[ActivityOutcome("Done")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class ObserveText : Activity<ObserveTextResult>
{
    [ActivityInput(Key = "text")]
    public string Text { get; set; } = "";

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(Complete(new ObserveTextResult(this.Text)));
}

public sealed record ObserveTextResult([property: Output(Key = "Result", Path = "result")] string Result);

// TEST ONLY. An installed activity its module makes unavailable, so the composed toolbox hides it and the catalog and the
// availability page say why. It is never placed or run.
[Activity("Fixture.WaitForApproval", Icon = "Hourglass")]
[ActivityOutcome("Done")]
public sealed class WaitForApproval : Activity<string>
{
    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(Complete("approved"));
}

// TEST ONLY. Makes Customer a selectable variable type, single or list, so a workflow can declare a typed
// collection variable. Enabled only by the composed runner for the typed collection completion journey.
[ShellFeature("ActivityDataSelectionProofTypes")]
public sealed class ActivityDataSelectionProofTypesFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddActivity<GetCustomer>();
        services.AddActivity<EchoValue>();
        services.AddActivity<ObserveText>();
        services.AddActivity<WaitForApproval>(options => options.UnavailableWhen(
            _ => "This host cannot run the approval wait. Use a user task instead."));
        services.AddSingleton<IVariableTypeDescriptorProvider, ProofVariableTypes>();
    }
}

public sealed class ProofVariableTypes : IVariableTypeDescriptorProvider
{
    public IEnumerable<TypeDescriptor> GetDescriptors() =>
    [
        new(typeof(Customer).FullName!, typeof(Customer), "Proof customer", "Proof", "json",
            new HashSet<CollectionKind> { CollectionKind.Single, CollectionKind.List }, true,
            new HashSet<string>(StringComparer.Ordinal) { "elsa.json" })
    ];
}
