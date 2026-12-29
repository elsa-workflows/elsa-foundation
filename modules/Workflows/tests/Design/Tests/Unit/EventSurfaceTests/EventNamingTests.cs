using Elsa.Events.Core.Contracts;
using Elsa.Workflows.Design.Core.Events;
using Xunit;

namespace Elsa.Workflows.Design.Tests.Unit.EventSurfaceTests;

/// <summary>
/// The draft events in <c>Elsa.Workflows.Design.Core</c> are a public promise that something publishes them, so a new
/// one must be added here together with its publisher.
/// </summary>
public sealed class EventNamingTests
{
    [Fact]
    public void A_draft_has_only_the_created_and_discarded_events()
    {
        var events = typeof(DraftCreated).Assembly
            .GetExportedTypes()
            .Where(type => type.Namespace == typeof(DraftCreated).Namespace && typeof(IEvent).IsAssignableFrom(type))
            .Select(type => type.Name)
            .Order();

        Assert.Equal([nameof(DraftCreated), nameof(DraftDiscarded)], events);
    }
}
