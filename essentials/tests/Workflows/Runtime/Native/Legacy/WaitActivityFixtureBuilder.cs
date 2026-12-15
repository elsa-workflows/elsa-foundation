namespace Kernel.Native;

public static partial class TestWf
{
    public static Trigger EventWait(string name) => EventWait(name, null, null);

    internal static Trigger EventWait(string name, string? correlation, DateTimeOffset? deadline) =>
        new KeyTrigger(EventCorrelation.Key(name), MatchStamp: null, AllowsTestDelivery: null, TracksResumption: false, MatchDeadline: deadline)
        {
            CompatibilityKey = correlation is null ? null : EventCorrelation.Key(name, correlation)
        };

    public static Node Delay(string id, Binding milliseconds) => Wf.Node<Delay>(id, ("Milliseconds", milliseconds));
    public static Node Event(string id, Binding name) => Wf.Node<Event>(id, ("EventName", name));
    public static Node Publish(string id, Binding name, Binding? payload = null) =>
        payload is null ? Wf.Node<PublishEvent>(id, ("EventName", name)) : Wf.Node<PublishEvent>(id, ("EventName", name), ("Payload", payload));

    public static Node Dispatch(string id, string workflow, bool wait, Binding? input = null, string mode = Modes.Balanced)
    {
        var node = Wf.Node<DispatchWorkflow>(id, ("Workflow", workflow), ("WaitForCompletion", wait), ("Mode", mode));
        if (input is not null) node.Inputs["Input"] = input;
        return node;
    }
}
