using System.Text.Json;
using Kernel.Native;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>A run that another build of Elsa saved while a failed item waited for its retry.</summary>
public sealed class RetryAfterUpgradeTests
{
    /// <summary>
    /// The saved state, as text: a run outlives the build that saved it. If this build describes the same workflow in other
    /// words, it refuses the retries of every run that is waiting when a host is upgraded.
    /// </summary>
    private const string SavedByAnotherBuild =
        """
        {
          "InterventionEnabled": true,
          "InterventionPolicy": 5,
          "Mode": "Balanced",
          "Started": true,
          "Next": 3,
          "Frames": {
            "f1": {
              "ActivityType": "HostedComposite:Tests.RetryableItems",
              "Id": "f1",
              "Node": "items",
              "Parent": null,
              "Tag": null,
              "State": {"version": 1, "state": 1},
              "Scope": null,
              "Attempt": 0
            },
            "f2": {
              "SelectiveRetry": true,
              "ActivityType": "RegisteredLeaf:Tests.ImportOrder",
              "Intervention": {
                "Id": "i3",
                "Fault": {"Code": "item.failed", "Message": "Repair this item."},
                "Outcome": "WaitForIntervention",
                "Version": 1
              },
              "RecoveryInputs": {"Number": 42},
              "OperationKey": "instance-1/activity/f2",
              "Id": "f2",
              "Node": "item",
              "Parent": "f1",
              "Tag": null,
              "State": null,
              "Scope": {"@iteration:6974656D73:item": "item"},
              "Attempt": 0,
              "RecoveryMaterial": {
                "workflow": "artifact-7",
                "root": "items",
                "variables": {},
                "parents": [{"Key": "item", "Parent": "items"}],
                "nodes": [
                  {
                    "Id": "item",
                    "Type": "RegisteredLeaf",
                    "Slot": "Items",
                    "Background": false,
                    "Children": [],
                    "Connections": [],
                    "Gateways": [],
                    "Captures": [],
                    "Inputs": [{"Key": "Number", "Kind": "LiteralBinding", "Value": {"Value": 42}}],
                    "Hosted": {
                      "Activity": "Tests.ImportOrder",
                      "PinnedVersion": "1.0.0",
                      "ResultRequired": false
                    }
                  },
                  {
                    "Id": "items",
                    "Type": "HostedComposite",
                    "Slot": null,
                    "Background": false,
                    "Children": ["item"],
                    "Connections": [],
                    "Gateways": [],
                    "Captures": [],
                    "Inputs": [],
                    "Hosted": {
                      "Activity": "Tests.RetryableItems",
                      "PinnedVersion": "1.0.0",
                      "ResultRequired": false
                    }
                  }
                ],
                "incidentStrategy": "Fault"
              }
            }
          },
          "Agenda": [],
          "Waits": {},
          "Variables": {},
          "Results": {},
          "TriggerNode": null,
          "Trigger": null
        }
        """;

    [Fact]
    public async Task A_run_saved_by_another_build_accepts_its_retry_and_runs_it()
    {
        using var services = RegisteredParallelTests.Host.BuildServices(collection =>
        {
            Activities.ActivityServiceCollectionExtensions.AddActivity<SelectiveItemRetryTests.RetryableItems>(collection);
            Activities.ActivityServiceCollectionExtensions.AddActivity<ImportOrder>(collection);
        });
        var workflow = NativeExecutableMapper.Map(
            Executable(Node("items", "Tests.RetryableItems",
                slots: [Slot("Items", Node("item", "Tests.ImportOrder", [Literal("Number", 42, "Int32")], version: "1.0.0"))])),
            KernelHostCapabilities.All, null, activityRegistry: services.GetRequiredService<Activities.IActivityRegistry>());
        var fail = true;
        NativeExecutionModel Open() => new(new WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (call, _) => ValueTask.FromResult(fail || (int?)call.Inputs["Number"] != 42
                ? new Transition(TransitionKind.Fault, Fault: new("item.failed", "Repair this item."))
                : new Transition(TransitionKind.Complete, "Imported.", Outcome: "Done"))
        });

        var run = await NativeTurn.StartAsync(Open(), workflow);
        run.State = JsonSerializer.Deserialize<NativeState>(SavedByAnotherBuild)!;

        var item = Assert.Single(run.Native.Frames.Values, frame => frame.Intervention is not null);
        fail = false;
        // The description is compared twice: when the retry is accepted, and when the accepted retry runs.
        run = await run.DeliverAsync(Open(), new Contract.Message("retry-1", NativeRetry.Kind,
            JsonSerializer.Serialize(new NativeRetry("operator-1", item.Id, item.Intervention!.Id, "repaired") { RequireSelective = true })));
        Assert.Contains(run.Recorded, entry => entry.ValueKind == JsonValueKind.String && entry.GetString()!.StartsWith("recovery:operator-1:Accepted:", StringComparison.Ordinal));
        run = await run.ResumeAsync(Open());

        Assert.Equal(Contract.ActorStatus.Finished, run.Status);
    }

    /// <summary>
    /// A saved run names the engine's node types and the kinds of binding by these names, and compares them when it continues.
    /// After 4.0, renaming one ends the runs that are in flight.
    /// </summary>
    [Fact]
    public void The_type_names_in_a_saved_run_are_fixed()
    {
        string[] Names(Type kind) => new[] { typeof(ActivityBase).Assembly, typeof(Finish).Assembly }
            .SelectMany(assembly => assembly.GetTypes()).Where(type => !type.IsAbstract && type.IsAssignableTo(kind))
            .Select(type => type.Name).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(["Finish", "GraphActivity", "HostedComposite", "SetCorrelationId", "SetInstanceName", "SetOutput", "SetVariable"],
            Names(typeof(ActivityBase)));
        Assert.Equal("RegisteredLeaf", typeof(RegisteredLeaf).Name);
        Assert.Equal(["ConvertedBinding", "ExpressionBinding", "HostExpressionBinding", "InstanceBinding", "LiteralBinding", "ResultBinding",
            "SegmentedResultBinding", "VariableBinding"], Names(typeof(Binding)));
    }

    // The workflow was published with 1.0.0. The upgrade brought 1.1.0, which gained an outcome.
    [Activities.Activity("Tests.ImportOrder"), Activities.Version("1.1.0"), Activities.ActivityOutcome("Done"), Activities.ActivityOutcome("Skipped")]
    public sealed class ImportOrder : Activities.IActivity
    {
        [Activities.ActivityInput] public int Number { get; set; }

        public ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) =>
            throw new InvalidOperationException("The test's host supplies the result.");
    }
}
