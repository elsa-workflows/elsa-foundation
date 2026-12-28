using Elsa.Activities;
using Elsa.Hosting;
using Elsa.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

if (args.Length != 2 || !int.TryParse(args[0], out var amount) || amount <= 0 ||
    !int.TryParse(args[1], out var limit) || limit < 0)
{
    Console.Error.WriteLine("Enter the expense and automatic approval limit in whole euros, e.g. 1250 500.");
    return 1;
}

var builder = Host.CreateApplicationBuilder();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddElsa(elsa => elsa
    .UseSqlite($"Data Source={Path.Combine(AppContext.BaseDirectory, "expenses.db")}")
    .ApplyMigrationsAtStart()
    .AddActivity<CheckPolicy>()
    .AddWorkflow<ExpenseReview>());

using var app = builder.Build();
await app.StartAsync();
var runner = app.Services.GetRequiredService<IWorkflowRunner>();
var result = await runner.RunAsync<ExpenseReview, Expense, string>(new(amount, limit));
Console.WriteLine($"{result.Status}: {result.Output}");
await app.StopAsync();
return result.Status == WorkflowRunStatus.Completed ? 0 : 1;

public sealed record Expense(int Amount, int Limit);

public sealed class ExpenseReview : WorkflowDefinition<Expense, string>
{
    protected override void Build(IWorkflowBuilder<Expense, string> workflow)
    {
        var route = workflow.CheckPolicy(
            amount: workflow.From(e => e.Amount),
            limit: workflow.From(e => e.Limit));
        workflow.Return(route.Result);
    }
}

[Activity("Expenses.CheckPolicy")]
public sealed class CheckPolicy : Activity<string>
{
    [ActivityInput] public int Amount { get; set; }
    [ActivityInput] public int Limit { get; set; }

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(Complete(Amount <= Limit ? "Auto-approved" : "Manager review"));
}