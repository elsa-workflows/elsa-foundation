using Elsa.Activities;
using Elsa.Workflows.Design.CodeGeneration.Generated;
using Elsa.Workflows.Design.Core.Authoring;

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
        var order = workflow.Sequence.PriceOrder(
            orderId: workflow.From(request => request.OrderId),
            quantity: workflow.From(request => request.Quantity),
            couponCode: workflow.From(request => request.CouponCode));
        workflow.Return(order.Result);
    }
}

public sealed class WaitingWorkflow : WorkflowDefinition<OrderRequest, string>
{
    protected override void Build(IWorkflowBuilder<OrderRequest, string> workflow)
    {
        workflow.Sequence.Event(eventName: "payment-received");
        workflow.Return(workflow.From(request => request.OrderId));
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
