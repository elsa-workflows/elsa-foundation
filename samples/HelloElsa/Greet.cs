using Elsa.Activities;

namespace HelloElsa;

/// <summary>An activity is a class. Its inputs are its public properties, and it can take services in its constructor.</summary>
public sealed class Greet : Activity<string>
{
    public string Name { get; set; } = "";

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(Complete($"Hello, {Name}!"));
}
