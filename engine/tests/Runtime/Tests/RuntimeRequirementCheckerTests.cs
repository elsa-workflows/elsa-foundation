using System.Text.Json;
using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Values;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class RuntimeRequirementCheckerTests
{
    [Fact]
    public void Check_reports_consumer_and_storage_driver_statuses_with_exact_ordering()
    {
        var checker = Checker(
            [new RuntimeActivityConsumerCapability("sample.consumer", ["2", "1"])],
            ["sample.driver"]);
        var subject = new RuntimeRequirementCheckSubject(
            "artifact-1",
            [
                new RuntimeRequirement("sample.consumer", "1"),
                new RuntimeRequirement("sample.consumer", "9"),
                new RuntimeRequirement("sample.missing", "1"),
                new RuntimeRequirement("sample.consumer", "1")
            ],
            [new RuntimeStorageDriverRequirement("sample.driver"), new RuntimeStorageDriverRequirement("sample.missing-driver")],
            []);

        var result = checker.Check(subject);

        Assert.False(result.IsSatisfied);
        Assert.Collection(
            result.Requirements,
            entry => AssertRequirement(entry, "sample.consumer", "1", RuntimeRequirementStatus.Available, ["1", "2"]),
            entry => AssertRequirement(entry, "sample.consumer", "9", RuntimeRequirementStatus.UnsupportedSchema, ["1", "2"]),
            entry => AssertRequirement(entry, "sample.missing", "1", RuntimeRequirementStatus.Missing, []));
        Assert.Collection(
            result.StorageDrivers,
            entry => Assert.Equal(("sample.driver", RuntimeRequirementStatus.Available), (entry.DriverKey, entry.Status)),
            entry => Assert.Equal(("sample.missing-driver", RuntimeRequirementStatus.Missing), (entry.DriverKey, entry.Status)));
        Assert.Empty(result.ActivityTypes);
    }

    [Fact]
    public void Check_reports_registered_activities_by_their_compatible_registration()
    {
        using var module = new ServiceCollection().AddActivity<InstalledActivity>().BuildServiceProvider();
        var checker = Checker([], [], module.GetRequiredService<IActivityRegistry>());

        var result = checker.Check(new("artifact-3", [], [],
        [
            Node("node-installed", "Sample.Installed", "1.0.0"),
            Node("node-newer-major", "Sample.Installed", "2.0.0"),
            Node("node-unknown", "sample.unknown", "1.0.0"),
            Node("node-other-consumer", "Sample.NotChecked", "1.0.0", "sample.other-consumer")
        ]));

        Assert.Collection(
            result.ActivityTypes,
            entry => AssertActivityType(entry, "Sample.Installed", ["node-installed"], RuntimeRequirementStatus.Available),
            entry => AssertActivityType(entry, "Sample.Installed", ["node-newer-major"], RuntimeRequirementStatus.MissingActivityType),
            entry => AssertActivityType(entry, "sample.unknown", ["node-unknown"], RuntimeRequirementStatus.MissingActivityType));
    }

    [Activity("Sample.Installed")]
    [Version("1.0.0")]
    private sealed class InstalledActivity : Elsa.Activities.Activity<Elsa.Activities.ActivityUnit>
    {
        protected override ValueTask<Elsa.Activities.ActivityTransition> ExecuteAsync(Elsa.Activities.ActivityExecutionContext context) => throw new NotSupportedException();
    }

    private static void AssertRequirement(
        RuntimeRequirementStatusEntry entry,
        string consumerKey,
        string schemaVersion,
        RuntimeRequirementStatus status,
        IReadOnlyCollection<string> supportedSchemaVersions)
    {
        Assert.Equal(consumerKey, entry.ConsumerKey);
        Assert.Equal(schemaVersion, entry.SchemaVersion);
        Assert.Equal(status, entry.Status);
        Assert.Equal(supportedSchemaVersions, entry.SupportedSchemaVersions);
    }

    private static void AssertActivityType(
        ActivityTypeStatusEntry entry,
        string typeAlias,
        IReadOnlyCollection<string> nodeIds,
        RuntimeRequirementStatus status)
    {
        Assert.Equal(typeAlias, entry.TypeAlias);
        Assert.Equal(nodeIds, entry.NodeIds);
        Assert.Equal(status, entry.Status);
    }

    private static RuntimeRequirementChecker Checker(
        IEnumerable<IRuntimeActivityConsumerCapability> consumers,
        IEnumerable<string> driverKeys,
        IActivityRegistry? registry = null)
    {
        var drivers = new RuntimeDurableValueStorageDriverRegistry(driverKeys.Select(key => new StubDriver(key)));
        return new(consumers, drivers, registry);
    }

    private static ExecutableNode Node(string id, string type, string version,
        string consumer = ActivityRegistry.CatalogConsumer) =>
        new(id, id, type, version, consumer, JsonSerializer.SerializeToElement(new { type, version }),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>());

    private sealed record StubDriver(string DriverKey) : IRuntimeDurableValueStorageDriver
    {
        public ValueTask<JsonElement> EncodeAsync(JsonElement value, RuntimeStoredValueContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<JsonElement> DecodeAsync(JsonElement encoding, RuntimeStoredValueContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

}
