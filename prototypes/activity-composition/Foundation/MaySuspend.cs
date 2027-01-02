namespace Innovation.ActivityComposition.Foundation;

public sealed record MaySuspend() : BooleanCharacteristic(
    MaySuspend.Id, "May suspend", "Can this invocation establish a durable wait in the caller's run?", Aggregation.Any)
{
    public const string Id = "elsa.may-suspend";
}

/// <summary>Model owner declarations for the fixture versions without editing the shipping activity classes.</summary>
public static class SuspensionContracts
{
    public static CompositionCatalog WithSuspension(this CompositionCatalog catalog)
    {
        const string provider = "Elsa.InlineActivities";
        var declarations = new Declarations();
        ActivityContract Owned(string typeKey)
        {
            var activity = new ActivityContract(typeKey, "1.0.0");
            catalog.Owner(activity, provider);
            return activity;
        }

        declarations
            .For<MaySuspend>(Owned("Elsa.Sequence"), false, "The sequence only schedules child work.")
            .For<MaySuspend>(Owned("Elsa.If"), false, "The condition only selects a branch.")
            .For<MaySuspend>(Owned("Elsa.WriteLine"), false, "Writes a line and completes inline.")
            .For<MaySuspend>(Owned("Elsa.Delay"), true, "Delay establishes a durable timer.")
            .For<MaySuspend>(Owned("Elsa.DispatchWorkflow"), Dispatch);
        return catalog.Define<MaySuspend>().Add(provider, declarations);
    }

    private static Fact Dispatch(Occurrence occurrence) =>
        ExecutionRules.ReadBoolean(occurrence.Node, "WaitForCompletion") switch
        {
            false => new(Answer.No, "Dispatch returns without waiting for the child run."),
            true => new(Answer.Yes, "WaitForCompletion is true. Dispatch waits for the child run."),
            null => new(Answer.Yes, "WaitForCompletion could be true at runtime.")
        };
}
