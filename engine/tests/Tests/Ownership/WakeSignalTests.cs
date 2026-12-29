using Elsa.Actors.Addressing;
using Elsa.Actors.Ownership;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Ownership;

public sealed class WakeSignalTests
{
    [Fact]
    public void A_listener_registered_during_a_send_receives_only_later_hints()
    {
        var signal = IWakeSignal.InProcess();
        var first = InstanceRef.In(2, "first");
        var second = InstanceRef.In(7, "second");
        var received = new List<InstanceRef>();
        var late = new List<InstanceRef>();
        signal.Listen(actor =>
        {
            received.Add(actor);
            if (actor == first) signal.Listen(late.Add);
        });

        signal.Send(first);
        Assert.Empty(late);
        signal.Send(second);

        Assert.Equal([first, second], received);
        Assert.Equal(second, Assert.Single(late));
    }

    [Fact]
    public void Separate_signals_do_not_share_listeners()
    {
        var left = IWakeSignal.InProcess();
        var right = IWakeSignal.InProcess();
        var actor = InstanceRef.In(2, "order");
        var received = new List<InstanceRef>();
        left.Listen(received.Add);

        right.Send(actor);
        Assert.Empty(received);
        left.Send(actor);
        Assert.Equal(actor, Assert.Single(received));
    }
}
