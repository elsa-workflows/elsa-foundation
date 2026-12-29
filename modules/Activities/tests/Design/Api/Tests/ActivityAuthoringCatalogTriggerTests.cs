using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Xunit;

namespace Elsa.Activities.Design.Api.Tests;

public sealed class ActivityAuthoringCatalogTriggerTests
{
    [Theory]
    [InlineData(true, ActivityExecutionType.Action, "Trigger")]
    [InlineData(false, ActivityExecutionType.Trigger, "Action")]
    public async Task The_pinned_registration_controls_catalog_trigger_capability(
        bool isTrigger, ActivityExecutionType storedType, string expected)
    {
        const string key = "Acme.RegisteredStart";
        var (definition, version) = Fixture(key, storedType);
        var registration = new ActivityDescriptor(key, version.Version, ActivityKind.Waiting, [], [], ["Done"], [], null,
            isTrigger, SideEffectProfile.ReplaySafe, false, false, null, new("Registered start"));
        var registry = new ActivityRegistry([new ActivityRegistration(registration,
            (_, _) => throw new InvalidOperationException("Catalog reads never create activities."))]);

        var view = await CatalogReaderFixture.ListAsync([definition], [version], activityRegistry: registry);

        Assert.Equal(expected, Assert.Single(view.Activities, item => item.ActivityVersionId == version.Id).ExecutionType);
        Assert.Equal(storedType, version.ExecutionType);
    }

    [Fact]
    public async Task Without_a_registration_the_catalog_shows_the_stored_execution_type()
    {
        var (definition, version) = Fixture("Acme.NotInstalled", ActivityExecutionType.Trigger);

        var view = await CatalogReaderFixture.ListAsync([definition], [version]);

        Assert.Equal("Trigger", Assert.Single(view.Activities, item => item.ActivityVersionId == version.Id).ExecutionType);
    }

    private static (ActivityDefinition, ActivityDefinitionVersion) Fixture(
        string activityTypeKey, ActivityExecutionType executionType)
    {
        var definition = new ActivityDefinition { Id = "definition", ActivityTypeKey = activityTypeKey, DisplayName = "Renamed activity" };
        var version = new ActivityDefinitionVersion("1.0.0", definition.Id)
        {
            Id = "version",
            ConsumerKey = "elsa.activity-registry",
            ExecutionType = executionType
        };
        return (definition, version);
    }
}
