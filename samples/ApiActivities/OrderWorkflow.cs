using Elsa.Workflows;

namespace ApiActivities;

public sealed record Order(string Product, int Quantity);

/// <summary>Places activities by their key and version, because activities without a class have no method on the builder.</summary>
public sealed class OrderWorkflow : WorkflowDefinition<Order, string>
{
    protected override void Build(IWorkflowBuilder<Order, string> workflow)
    {
        var price = workflow.Add<object, decimal>("Shop.Products.GetPrice@1.0.0", step => step
            .From("Product", workflow.From(order => order.Product)));
        workflow.WriteLine(text: workflow.Expression<string>("JavaScript", "'Price: ' + args.price", ("price", price.Result)));

        var number = workflow.Add<object, string>("Shop.Orders.Place@1.0.0", step => step
            .From("Product", workflow.From(order => order.Product))
            .From("Quantity", workflow.From(order => order.Quantity)));

        var trackingCode = workflow.Add<object, string>("Shop.Shipments.Book@1.0.0", step => step
            .From("Order", number.Result)
            .From("ApiKey", workflow.Secret("shop-api-key")));

        workflow.Add<object, bool>("Shop.Orders.Confirm@1.0.0", step => step
            .From("Order", number.Result)
            .From("TrackingCode", trackingCode.Result));
        workflow.Return(trackingCode.Result);
    }
}
