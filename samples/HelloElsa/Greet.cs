using Elsa.Activities;

namespace HelloElsa;

/// <summary>An activity is a class. Its inputs are properties, and it can take services in its constructor.</summary>
[Activity("HelloElsa.Greet")]
public sealed class Greet : Activity<string>
{
    [ActivityInput]
    public string Name { get; set; } = "";

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(Complete($"Hello, {Name}!"));
}
