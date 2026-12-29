using Elsa.Workflows.Engine.Durable;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Durable;

public sealed class OperatorRefusalTests
{
    /// <summary>The text is stored in the history of an actor and is counted there, so renaming a reason must not change it.</summary>
    [Fact]
    public void The_history_keeps_these_words_for_the_reasons()
    {
        Assert.Equal("""{"Outcome":"refused","Operation":"op-1","Reason":"failed-delivery"}""", OperatorRefusal.FailedDelivery.Entry("op-1"));
        Assert.Equal(["parked", "target", "selection", "clearing", "outstanding", "protected", "unavailable", "plan", "page", "failed-delivery"],
            Enum.GetValues<OperatorRefusal>().Select(reason => System.Text.Json.JsonDocument.Parse(reason.Entry("op-1")).RootElement.GetProperty("Reason").GetString()));
    }
}
