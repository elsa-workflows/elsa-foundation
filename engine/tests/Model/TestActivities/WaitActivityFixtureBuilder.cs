namespace Elsa.Workflows.Engine.Model;

internal static partial class TestWf
{
    public static Trigger EventWait(string name) =>
        new KeyTrigger(EventKey.Of(name), MatchStamp: null, AllowsTestDelivery: true, TracksResumption: false);

    public static Node Delay(string id, Binding milliseconds) => Node<Delay>(id, ("Milliseconds", milliseconds));
    public static Node Event(string id, Binding name) => Node<Event>(id, ("EventName", name));
    public static Node Publish(string id, Binding name, Binding? payload = null) =>
        payload is null ? Node<PublishEvent>(id, ("EventName", name)) : Node<PublishEvent>(id, ("EventName", name), ("Payload", payload));

    public static Node Dispatch(string id, string workflow, bool wait, Binding? input = null, string mode = Modes.Balanced)
    {
        var node = Node<DispatchWorkflow>(id, ("Workflow", workflow), ("WaitForCompletion", wait), ("Mode", mode));
        if (input is not null) node.Inputs["Input"] = input;
        return node;
    }
}
