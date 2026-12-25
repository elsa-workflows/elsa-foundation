using Elsa.Activities;

namespace Acme.Elsa3MigrationFixture;

/// <summary>
/// The fixture export's custom Elsa 3 activity under its Elsa 3 type name, so the converter resolves it verbatim as a
/// catalog key. It completes at once, which is enough for the fixture's definitions to publish; nothing runs them.
/// </summary>
[Activity("Acme.NotifyCustomer"), Version("1.0.0")]
public sealed class NotifyCustomer : Activity<ActivityUnit>
{
    [ActivityInput(Key = "text"), Required]
    public string? Text { get; set; }

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(Complete(ActivityUnit.Value));
}
