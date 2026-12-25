using Elsa.Activities;
using Elsa.Workflows;

namespace Elsa.Hosting.Tests;

public sealed record BasketLine(string Product, int Quantity);

public sealed record Basket(Address To, int Discount, List<BasketLine> Lines);

[Activity("Tests.PriceLine"), Version("2.1.0")]
public sealed class PriceLine(IPriceList prices) : Activity<decimal>
{
    [ActivityInput]
    public BasketLine? Line { get; set; }

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(Complete(prices.PriceOf(Line!.Product) * Line.Quantity));
}

public abstract class BasketWorkflow : WorkflowDefinition<Basket, string>
{
    protected static WorkflowValue<string> Text(IWorkflowBuilder<Basket, string> workflow, string script, params (string, IWorkflowValue)[] arguments) =>
        workflow.Expression<string>("JavaScript", script, arguments);
}

public sealed class IfWorkflow : BasketWorkflow
{
    protected override void Build(IWorkflowBuilder<Basket, string> workflow)
    {
        workflow.If(
            workflow.Expression<bool>("JavaScript", "args.discount > 10", ("discount", workflow.From(basket => basket.Discount))),
            then => then.Return(workflow.Value("needs approval")));
        workflow.Return(workflow.Value("fine"));
    }
}

public sealed class SwitchWorkflow : BasketWorkflow
{
    protected override void Build(IWorkflowBuilder<Basket, string> workflow) => workflow.Switch(
        workflow.From(basket => basket.To.City),
        new()
        {
            ["Ghent"] = ghent => ghent.Return(workflow.Value("by bike")),
            ["Paris"] = paris => paris.Return(workflow.Value("by train")),
            [""] = empty => empty.Return(workflow.Value("no address"))
        },
        other => other.Return(workflow.Value("by post")));
}

public sealed class AddressWorkflow : BasketWorkflow
{
    protected override void Build(IWorkflowBuilder<Basket, string> workflow)
    {
        var address = workflow.Variable("Address", "known");
        workflow.Switch(
            workflow.From(basket => basket.To.City),
            new() { [""] = empty => empty.Set(address, workflow.Value("no address")) });
        workflow.Return(Text(workflow, "`${args.address}, no delivery`", ("address", address.Value)));
    }
}

public sealed class WhileWorkflow : BasketWorkflow
{
    protected override void Build(IWorkflowBuilder<Basket, string> workflow)
    {
        var count = workflow.Variable("Count", 0);
        workflow.While(
            workflow.Expression<bool>("JavaScript", "variables.Count < 3"),
            body => body.Set(count, workflow.Expression<int>("JavaScript", "variables.Count + 1")));
        workflow.Return(Text(workflow, "`counted to ${args.count}`", ("count", count.Value)));
    }
}

public sealed class DoWhileWorkflow : BasketWorkflow
{
    protected override void Build(IWorkflowBuilder<Basket, string> workflow)
    {
        var count = workflow.Variable("Count", 0);
        workflow.DoWhile(body => body.Set(count, workflow.Expression<int>("JavaScript", "variables.Count + 1")), workflow.Value(false));
        workflow.Return(Text(workflow, "`ran ${variables.Count} time`"));
    }
}

public sealed class ForWorkflow : BasketWorkflow
{
    protected override void Build(IWorkflowBuilder<Basket, string> workflow)
    {
        var numbers = workflow.Variable("Numbers", "");
        workflow.For(1, 6, (body, number) => body.Set(numbers, Text(workflow, "variables.Numbers + args.number", ("number", number))), step: 2);
        workflow.Return(numbers.Value);
    }
}

public sealed class ForEachWorkflow : BasketWorkflow
{
    protected override void Build(IWorkflowBuilder<Basket, string> workflow)
    {
        var list = workflow.Variable("List", "");
        workflow.ForEach(workflow.From(basket => basket.Lines), (body, line) =>
            body.Set(list, Text(workflow, "`${variables.List}${args.line.quantity} ${args.line.product}, `", ("line", line))));
        workflow.Return(list.Value);
    }
}

public sealed class ParallelForEachWorkflow : BasketWorkflow
{
    protected override void Build(IWorkflowBuilder<Basket, string> workflow)
    {
        var list = workflow.Variable("List", "");
        workflow.ParallelForEach(workflow.From(basket => basket.Lines), (body, line) =>
            body.Set(list, Text(workflow, "`${variables.List}${args.line.quantity} ${args.line.product}, `", ("line", line))), 2);
        workflow.Return(list.Value);
    }
}

/// <summary>The inner body reads the outer loop's item.</summary>
public sealed class NestedForEachWorkflow : BasketWorkflow
{
    protected override void Build(IWorkflowBuilder<Basket, string> workflow)
    {
        var pairs = workflow.Variable("Pairs", "");
        workflow.ForEach(workflow.Value<string[]>(["a", "b"]), (outer, letter) =>
            outer.ForEach(workflow.Expression<string[]>("JavaScript", "['1', '2']"), (inner, digit) =>
                inner.Set(pairs, Text(workflow, "variables.Pairs + args.letter + args.digit + ' '", ("letter", letter), ("digit", digit)))));
        workflow.Return(pairs.Value);
    }
}

public sealed class ParallelWorkflow : BasketWorkflow
{
    protected override void Build(IWorkflowBuilder<Basket, string> workflow)
    {
        var stock = workflow.Variable("Stock", "");
        var price = workflow.Variable("Price", "");
        workflow.Parallel(
            branch => branch.Set(stock, workflow.Value("in stock")),
            branch => branch.Set(price, workflow.Value("10 euro")));
        workflow.Return(Text(workflow, "`${variables.Stock}, ${variables.Price}`"));
    }
}

/// <summary>An activity takes a value that the script computed, and the script takes the activity's result.</summary>
public sealed class ActivityResultWorkflow : BasketWorkflow
{
    protected override void Build(IWorkflowBuilder<Basket, string> workflow)
    {
        var order = workflow.PriceOrder(orderId: "A1", quantity: workflow.Expression<int>("JavaScript", "1 + 2"));
        workflow.Return(Text(workflow, "`${args.order.orderId} costs ${args.order.total}`", ("order", order.Result)));
    }
}

/// <summary>The example of the README, without its wait.</summary>
public sealed class TotalWorkflow : WorkflowDefinition<Basket, decimal>
{
    protected override void Build(IWorkflowBuilder<Basket, decimal> workflow)
    {
        var total = workflow.Variable("Total", 0m);
        workflow.ForEach(workflow.From(basket => basket.Lines), (body, line) =>
        {
            var price = body.PriceLine(line: line);
            body.Set(total, workflow.Expression<decimal>("JavaScript", "variables.Total + args.price", ("price", price.Result)));
        });
        workflow.Return(total.Value);
    }
}

public sealed class NoResultWorkflow : WorkflowDefinition<Basket>
{
    protected override void Build(IWorkflowBuilder<Basket> workflow) => workflow.WriteLine(text: workflow.From(basket => basket.To.City));
}

/// <summary>A variable can belong to a branch or a loop body. It starts again on each pass.</summary>
public sealed class BodyVariableWorkflow : BasketWorkflow
{
    protected override void Build(IWorkflowBuilder<Basket, string> workflow)
    {
        var all = workflow.Variable("All", "");
        workflow.For(0, 2, (body, _) =>
        {
            var pass = body.Variable("Pass", "new ");
            body.Set(all, Text(workflow, "variables.All + args.pass", ("pass", pass.Value)));
            body.Set(pass, workflow.Value("used "));
        });
        workflow.Return(all.Value);
    }
}
