using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Contracts;
using Elsa.Workflows.Engine.Model;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

// #7141: the details decode a value through the storage driver that keeps it, and say so when a value is not stored at all.
public sealed partial class EngineRunVariablesTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Details_show_what_a_storage_driver_keeps_and_never_a_memory_only_value(bool driverFails)
    {
        const string memory = WellKnownRuntimeDurableValueStorageDrivers.Memory;
        var driver = new RememberingStorageDriver();
        var ended = await BurstRun.StartAsync(Modes.Balanced, new()
            {
                Drivers = [driver],
                Input = new() { ["Code"] = Canary, ["Contract"] = "a contract", ["Name"] = "Ada" },
                Inputs =
                [
                    new("Code", new("String"), true) { StorageDriverKey = memory },
                    new("Contract", new("String"), true) { StorageDriverKey = RememberingStorageDriver.Key },
                    new("Name", new("String"), true)
                ],
                OutputDrivers = new() { ["Empty"] = RememberingStorageDriver.Key, ["Receipt"] = RememberingStorageDriver.Key, ["Secret"] = memory }
            },
            Sequence("root",
                SetOutput("plain", "Plain", Literal("value", 1, "Int32")),
                SetOutput("empty", "Empty", Literal("value", null)),
                SetOutput("receipt", "Receipt", VariableRead("value", "blob")),
                SetOutput("secret", "Secret", VariableRead("value", "card"))),
            StoredVariable(RememberingStorageDriver.Key, "blob", "Blob", "in the blob store", "String"),
            StoredVariable(memory, "card", "Card", Canary, "String"));
        var recorded = (JsonObject)ended.Turn.RecordedOutput!;
        var reads = new Reads((Run("ended", ActorStatus.Finished, ended.Executable.Identity.ArtifactId, endedAt: 2_000), ended.Checkpoints[^1]))
        {
            TerminalOutput = new(2_000, """["Empty","Plain","Receipt","Secret"]""", false, Encoding.UTF8.GetBytes(recorded.ToJsonString()))
        };
        using var shell = await ShellAsync(reads, ended.Executable, values: true, driver);
        driver.Fails = driverFails;

        var view = await DetailsAsync(shell, "ended");

        Assert.Equal(["Blob=" + (driverFails ? "redacted:Storage driver 'Acme.BlobStorageDriver' cannot read the value." : "\"in the blob store\""),
            "Card=redacted:Memory-only values are not saved."], Describe(view));
        Assert.Equal(["Code=redacted:Memory-only values are not saved.", "Contract=" + (driverFails ? "redacted:Storage driver 'Acme.BlobStorageDriver' cannot read the value." : "\"a contract\""),
            "Name=\"Ada\""], Describe(view.Inputs!));
        Assert.Equal(["Empty=null", "Plain=1", "Receipt=" + (driverFails ? "The retained workflow output is unavailable." : "\"in the blob store\""),
            "Secret=Memory-only values are not saved."], Outputs(view));
        Assert.DoesNotContain(Canary, JsonSerializer.Serialize(view), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Details_fetch_no_stored_value_for_a_reader_who_may_not_see_it()
    {
        var driver = new RememberingStorageDriver();
        var ended = await BurstRun.StartAsync(Modes.Balanced, new()
            {
                Drivers = [driver], Input = new() { ["Contract"] = Canary },
                Inputs = [new("Contract", new("String"), true) { StorageDriverKey = RememberingStorageDriver.Key }]
            }, Sequence("root"),
            StoredVariable(RememberingStorageDriver.Key, "blob", "Blob", Canary, "String"));
        using var shell = await ShellAsync(new Reads((Run("ended", ActorStatus.Finished, ended.Executable.Identity.ArtifactId, endedAt: 2_000), ended.Checkpoints[^1])),
            ended.Executable, values: false, driver);

        var view = await DetailsAsync(shell, "ended");

        Assert.Equal(2, driver.Stored.Count);
        Assert.Equal(0, driver.Fetches);
        Assert.Equal(["Blob=redacted:Caller is not authorized to inspect sensitive values."], Describe(view));
        Assert.Equal(["Contract=redacted:Caller is not authorized to inspect sensitive values."], Describe(view.Inputs!));
    }

    private static string[] Outputs(WorkflowInstanceDetailsView view) => view.Outputs.OrderBy(output => output.Key, StringComparer.Ordinal)
        .Select(output => $"{output.Key}={output.Value.RedactionReason ?? output.Value.Value!.Value.GetRawText()}").ToArray();
}
