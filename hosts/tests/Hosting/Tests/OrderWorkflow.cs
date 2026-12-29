using Elsa.Activities;
using Elsa.Workflows;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Hosting.Tests;

public sealed record OrderRequest(string OrderId, int Quantity, string? CouponCode = null);

public sealed record OrderResult(string OrderId, decimal Total);

public interface IPriceList
{
    decimal PriceOf(string orderId);
}

/// <summary>Needs a service of the app, and takes and returns the app's own types.</summary>
[Activity("Tests.PriceOrder")]
public sealed class PriceOrder(IPriceList prices) : Activity<OrderResult>
{
    [ActivityInput]
    public string OrderId { get; set; } = "";

    [ActivityInput]
    public int Quantity { get; set; }

    [ActivityInput]
    public string? CouponCode { get; set; }

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        if (Quantity <= 0)
            throw new InvalidOperationException("An order needs a quantity.");
        var discount = CouponCode is null ? 0 : 1;
        return ValueTask.FromResult(Complete(new OrderResult(OrderId, prices.PriceOf(OrderId) * Quantity - discount)));
    }
}

public sealed class OrderWorkflow : WorkflowDefinition<OrderRequest, OrderResult>
{
    protected override void Build(IWorkflowBuilder<OrderRequest, OrderResult> workflow)
    {
        var order = workflow.PriceOrder(
            orderId: workflow.From(request => request.OrderId),
            quantity: workflow.From(request => request.Quantity),
            couponCode: workflow.From(request => request.CouponCode));
        workflow.Return(order.Result);
    }
}

/// <summary>Has no attributes, so its key, inputs and outputs follow from the class. An input that isn't set keeps the class's own value.</summary>
public sealed class PrintLabel : Activity<PrintedLabel>
{
    public required string Text { get; set; }
    public int Copies { get; set; } = 2;
    public string Size { get; set; } = "A6";
    public Shipping Shipping { get; init; } = Shipping.Express;

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(Complete(new PrintedLabel($"{Copies} x {Text} on {Size}, {Shipping}", Error: null)));
}

public sealed record PrintedLabel(string Summary, string? Error);

public sealed class LabelWorkflow : WorkflowDefinition<OrderRequest, string>
{
    protected override void Build(IWorkflowBuilder<OrderRequest, string> workflow) =>
        workflow.Return(workflow.PrintLabel(text: workflow.From(request => request.OrderId)).Outputs.Summary);
}

public sealed class SecretLabelWorkflow : WorkflowDefinition<OrderRequest>
{
    protected override void Build(IWorkflowBuilder<OrderRequest> workflow) => workflow.PrintLabel(text: workflow.Secret("label-key"));
}

/// <summary>Returns two activities that one class serves. Neither has a class of its own.</summary>
public sealed class Calculations : IActivitySource
{
    public IEnumerable<ActivityRegistration> Activities() =>
    [
        Calculation("Tests.Add", (left, right) => left + right),
        Calculation("Tests.Multiply", (left, right) => left * right)
    ];

    private static ActivityRegistration Calculation(string key, Func<int, int, int> calculate) => new(
        new(key, "1.0.0", ActivityKind.Leaf, [new("Left", "Int32", true), new("Right", "Int32", true)], [], ["Done"], [], null, false,
            SideEffectProfile.ReplaySafe, false, false, null, new(key)) { Result = new("Int32") },
        (_, inputs) => new Calculate(calculate(inputs.Get<int>("Left"), inputs.Get<int>("Right"))));

    private sealed class Calculate(int answer) : Activity<int>
    {
        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) => ValueTask.FromResult(Complete(answer));
    }
}

public sealed class CalculationWorkflow : WorkflowDefinition<OrderRequest, int>
{
    protected override void Build(IWorkflowBuilder<OrderRequest, int> workflow)
    {
        var sum = workflow.Add<object, int>("Tests.Add@1.0.0", step => step.From("Left", workflow.From(request => request.Quantity)).Value("Right", 4), "add");
        workflow.Return(workflow.Add<object, int>("Tests.Multiply@1.0.0", step => step.From("Left", sum.Result).Value("Right", 10), "multiply").Result);
    }
}

public sealed class WaitingWorkflow : WorkflowDefinition<OrderRequest, string>
{
    protected override void Build(IWorkflowBuilder<OrderRequest, string> workflow)
    {
        workflow.Event(eventName: "payment-received");
        workflow.Return(workflow.From(request => request.OrderId));
    }
}

public sealed class SingletonWorkflow : WorkflowDefinition<OrderRequest>
{
    protected override void Build(IWorkflowBuilder<OrderRequest> workflow)
    {
        workflow.ActivationStrategy = ActivationStrategyBuiltIns.Singleton;
        workflow.Event(eventName: "payment-received");
    }
}

/// <summary>Allows one active run per customer, whose id is the part of the correlation id before the first dash.</summary>
public sealed class OnePerCustomer : IWorkflowActivationStrategy
{
    public const string Name = "Tests.OnePerCustomer";

    public string Alias => Name;
    public string DisplayName => "One per customer";
    public string Description => "Only one run can be active at a time for each customer.";
    public bool RequiresCorrelationId => true;
    public string GetExclusiveKey(WorkflowActivationContext context) => context.CorrelationId!.Split('-')[0];
}

public sealed class OnePerCustomerWorkflow : WorkflowDefinition<OrderRequest>
{
    protected override void Build(IWorkflowBuilder<OrderRequest> workflow)
    {
        workflow.ActivationStrategy = OnePerCustomer.Name;
        workflow.Event(eventName: "payment-received");
    }
}

public enum Shipping { Standard, Express }

public sealed record Address(string City);

/// <summary>Has properties of the app's own types that no activity takes.</summary>
public sealed record ShipmentRequest(Address To, Shipping Shipping, Shipping? Fallback, Address[] Stops, List<Shipping> Allowed);

public sealed class ShipmentWorkflow : WorkflowDefinition<ShipmentRequest, Address>
{
    protected override void Build(IWorkflowBuilder<ShipmentRequest, Address> workflow) => workflow.Return(workflow.From(request => request.To));
}

/// <summary>Stands for a class whose code changes between two releases of the app.</summary>
public sealed class ChangingWorkflow : WorkflowDefinition<OrderRequest, string>
{
    public static string Answer { get; set; } = "";

    protected override void Build(IWorkflowBuilder<OrderRequest, string> workflow) => workflow.Return(workflow.Value(Answer));
}
