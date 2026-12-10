using System.Reflection;
using Elsa.Activities.DispatchWorkflow.Design;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Activities.DispatchWorkflow.Runtime.Models;
using Elsa.Activities.Runtime.Core;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Activity = Elsa.Activities.DispatchWorkflow.Runtime.Activities.DispatchWorkflow;
using LegacyActivityInputAttribute = Elsa.Activities.Runtime.Core.Attributes.ActivityInputAttribute;
using LegacyActivityOutcomeAttribute = Elsa.Activities.Runtime.Core.Attributes.ActivityOutcomeAttribute;
using LegacyOutputAttribute = Elsa.Activities.Runtime.Core.Attributes.OutputAttribute;

namespace Elsa.Activities.DispatchWorkflow.Tests;

public sealed class DispatchWorkflowContractTests
{
    [Fact]
    public void Design_feature_remains_inheritable_with_virtual_configuration()
    {
        AssertFeatureCanBeSpecialized(typeof(DispatchWorkflowDesignFeature));
    }

    [Fact]
    public void Activity_exposes_stable_schema_defaults_editor_and_outcomes()
    {
        Assert.Equal(DispatchWorkflowConstants.ActivityType, Activity.ActivityType);

        var inputs = typeof(Activity).GetProperties()
            .Where(property => property.GetCustomAttribute<LegacyActivityInputAttribute>() is not null)
            .ToDictionary(property => property.Name, StringComparer.Ordinal);
        var outputs = typeof(DispatchWorkflowActivityResult).GetProperties()
            .Where(property => property.GetCustomAttribute<LegacyOutputAttribute>() is not null)
            .ToDictionary(property => property.Name, StringComparer.Ordinal);

        Assert.Equal(
            new[] { nameof(Activity.WorkflowDefinitionId), nameof(Activity.Inputs), nameof(Activity.WaitForCompletion), nameof(Activity.CancelChildOnParentCancellation), nameof(Activity.CorrelationId) },
            inputs.Keys.OrderBy(InputOrder).ToArray());
        Assert.Equal(
            new[] { nameof(DispatchWorkflowActivityResult.ChildWorkflowExecutionId), nameof(DispatchWorkflowActivityResult.Output), nameof(DispatchWorkflowActivityResult.Status) },
            outputs.Keys.Order(StringComparer.Ordinal).ToArray());
        // The stored terminal result is not an output (spec 1245 FR-004).
        Assert.Null(typeof(DispatchWorkflowActivityResult).GetProperty(nameof(DispatchWorkflowActivityResult.Terminal))!
            .GetCustomAttribute<LegacyOutputAttribute>());

        var workflowId = inputs[nameof(Activity.WorkflowDefinitionId)].GetCustomAttribute<LegacyActivityInputAttribute>();
        Assert.NotNull(workflowId);
        Assert.Equal(ActivityInputUIHints.Dropdown, workflowId!.UIHint);
        Assert.Equal(DispatchWorkflowConstants.WorkflowDefinitionOptionsKey, workflowId.OptionsProvider);

        Assert.Equal("false", inputs[nameof(Activity.WaitForCompletion)].GetCustomAttribute<LegacyActivityInputAttribute>()?.DefaultValue);
        Assert.Equal("true", inputs[nameof(Activity.CancelChildOnParentCancellation)].GetCustomAttribute<LegacyActivityInputAttribute>()?.DefaultValue);
        Assert.Equal(typeof(string), outputs[nameof(DispatchWorkflowActivityResult.ChildWorkflowExecutionId)].PropertyType);
        Assert.Equal(typeof(string), outputs[nameof(DispatchWorkflowActivityResult.Status)].PropertyType);
        Assert.Equal(typeof(System.Text.Json.JsonElement?), outputs[nameof(DispatchWorkflowActivityResult.Output)].PropertyType);
        var output = outputs[nameof(DispatchWorkflowActivityResult.Output)].GetCustomAttribute<LegacyOutputAttribute>()!;
        Assert.Equal("Output", output.Key);
        Assert.Equal("output", output.Path);
        Assert.False(output.IsRequired);
        // The declared loss (ADR 0046 V6): protected and externally stored child outputs are left out.
        Assert.Contains("left out", output.Description, StringComparison.Ordinal);
        Assert.Contains("dispatch.child-output-withheld", output.Description, StringComparison.Ordinal);
        Assert.True(outputs[nameof(DispatchWorkflowActivityResult.Status)].GetCustomAttribute<LegacyOutputAttribute>()!.IsRequired);

        Assert.Equal(
            new[] { "Dispatched", "Completed", "Faulted", "Cancelled", "DispatchFailed" },
            typeof(Activity).GetCustomAttributes<LegacyActivityOutcomeAttribute>().Select(attribute => attribute.Key).ToArray());
    }

    [Fact]
    public void Clr_catalog_discovers_one_dispatch_workflow_contract()
    {
        var folder = Directory.CreateTempSubdirectory("dispatch-workflow-catalog-");
        try
        {
            File.Copy(typeof(Activity).Assembly.Location, Path.Join(folder.FullName, Path.GetFileName(typeof(Activity).Assembly.Location)));
            var scanner = new ClrAssemblyScanner(
                new ActivityTypeVersionResolver(),
                new ActivityTypeCategoryResolver(),
                NullLogger<ClrAssemblyScanner>.Instance);

            var model = Assert.Single(scanner.Scan(folder.FullName), candidate => candidate.ActivityTypeKey == DispatchWorkflowConstants.ActivityType);

            Assert.Equal(5, model.Inputs.Count());
            Assert.Equal(
                new[] { "ChildWorkflowExecutionId", "Output", "Status" },
                model.Outputs.Select(output => output.Name).Order(StringComparer.Ordinal).ToArray());
            var workflowId = model.Inputs.Single(input => input.Name == nameof(Activity.WorkflowDefinitionId));
            Assert.Equal(ActivityInputUIHints.Dropdown, workflowId.UiHint);
            Assert.Equal(
                DispatchWorkflowConstants.WorkflowDefinitionOptionsKey,
                workflowId.UISpecifications?.GetProperty("optionsProvider").GetProperty("key").GetString());
            Assert.False(model.Inputs.Single(input => input.Name == nameof(Activity.WaitForCompletion)).DefaultValue?.GetBoolean());
            Assert.True(model.Inputs.Single(input => input.Name == nameof(Activity.CancelChildOnParentCancellation)).DefaultValue?.GetBoolean());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Wait_mode_uses_stable_nonexpiring_bookmark_contract()
    {
        Assert.Equal("Elsa.Activities.DispatchWorkflow.ChildCompleted", DispatchWorkflowConstants.WaitStimulusType);
        Assert.Equal("resume-target:dispatch-workflow-completed", DispatchWorkflowConstants.CompletionResumeTargetId);

        var identity = new WorkflowDispatchIdentity("parent-1", "activity-1");
        Assert.StartsWith("bookmark:dispatch-wait:v1:", identity.WaitBookmarkId, StringComparison.Ordinal);
        Assert.StartsWith("stimulus:dispatch-wait:v1:", identity.WaitStimulusHash, StringComparison.Ordinal);
    }

    [Fact]
    public void Terminal_result_snapshots_its_diagnostics_and_carries_no_child_outputs()
    {
        var metadata = new Dictionary<string, string> { ["trace"] = "abc" };

        var result = new DispatchWorkflowResult("child-1", WorkflowDispatchStatus.Completed, metadata);
        metadata["trace"] = "mutated";

        Assert.Equal("child-1", result.ChildWorkflowExecutionId);
        Assert.Equal(WorkflowDispatchStatus.Completed, result.Status);
        Assert.Equal("abc", result.DiagnosticMetadata["trace"]);
        // Spec 1245 FR-004: the diagnostics-view output entries are gone.
        Assert.Null(typeof(DispatchWorkflowResult).GetProperty("Outputs"));
        Assert.DoesNotContain("\"outputs\"", System.Text.Json.JsonSerializer.Serialize(result), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(WorkflowDispatchStatus.Faulted)]
    [InlineData(WorkflowDispatchStatus.Cancelled)]
    public void NonSuccessResult_RejectsCallerSuppliedDiagnostics(WorkflowDispatchStatus status)
    {
        Assert.Throws<ArgumentException>(() => new DispatchWorkflowResult(
            "child-1",
            status,
            diagnosticMetadata: new Dictionary<string, string>
            {
                ["exceptionType"] = "SecretException",
                ["stackTrace"] = "secret stack",
                ["message"] = "secret message"
            }));
    }

    [Theory]
    [InlineData(WorkflowDispatchStatus.Completed)]
    [InlineData(WorkflowDispatchStatus.Faulted)]
    [InlineData(WorkflowDispatchStatus.Cancelled)]
    [InlineData(WorkflowDispatchStatus.DispatchFailed)]
    public void ParentResumePayload_AcceptsExactlySupportedChildTerminalStatuses(WorkflowDispatchStatus status)
    {
        var identity = new WorkflowDispatchIdentity("parent-1", "activity-1");
        var result = status switch
        {
            WorkflowDispatchStatus.Faulted => new DispatchWorkflowResult(
                identity.ChildWorkflowExecutionId,
                status,
                diagnosticMetadata: new Dictionary<string, string>
                {
                    [DispatchWorkflowDiagnostics.CodeKey] = DispatchWorkflowDiagnostics.FaultedCode,
                    [DispatchWorkflowDiagnostics.CategoryKey] = DispatchWorkflowDiagnostics.Category,
                    [DispatchWorkflowDiagnostics.SummaryKey] = DispatchWorkflowDiagnostics.FaultedSummary,
                    [DispatchWorkflowDiagnostics.IncidentCountKey] = "1",
                    [DispatchWorkflowDiagnostics.IncidentIdsTruncatedKey] = "false",
                    ["incidentId.000"] = "incident-a"
                }),
            WorkflowDispatchStatus.Cancelled => new DispatchWorkflowResult(
                identity.ChildWorkflowExecutionId,
                status,
                diagnosticMetadata: new Dictionary<string, string>
                {
                    [DispatchWorkflowDiagnostics.CodeKey] = DispatchWorkflowDiagnostics.CancelledCode,
                    [DispatchWorkflowDiagnostics.CategoryKey] = DispatchWorkflowDiagnostics.Category,
                    [DispatchWorkflowDiagnostics.SummaryKey] = DispatchWorkflowDiagnostics.CancelledSummary
                }),
            WorkflowDispatchStatus.DispatchFailed => new DispatchWorkflowResult(
                identity.ChildWorkflowExecutionId,
                status,
                diagnosticMetadata: new Dictionary<string, string>
                {
                    [DispatchWorkflowDiagnostics.CodeKey] = DispatchWorkflowDiagnostics.DispatchFailedCode,
                    [DispatchWorkflowDiagnostics.CategoryKey] = DispatchWorkflowDiagnostics.DeliveryCategory,
                    [DispatchWorkflowDiagnostics.SummaryKey] = DispatchWorkflowDiagnostics.DispatchFailedSummary,
                    [DispatchWorkflowDiagnostics.DeliveryIncidentIdKey] = identity.DeliveryIncidentId(0)
                }),
            _ => new DispatchWorkflowResult(identity.ChildWorkflowExecutionId, status)
        };

        var payload = new WorkflowDispatchParentResumePayload(
            identity.DispatchId,
            "parent-1",
            "activity-1",
            identity.ChildWorkflowExecutionId,
            identity.WaitBookmarkId,
            DispatchWorkflowConstants.WaitStimulusType,
            identity.WaitStimulusHash,
            result,
            status == WorkflowDispatchStatus.Completed ? System.Text.Json.JsonDocument.Parse("{}").RootElement : null,
            status == WorkflowDispatchStatus.Completed ? [] : null);

        Assert.Equal(status, payload.Result.Status);
    }

    [Theory]
    [InlineData(WorkflowDispatchStatus.Faulted)]
    [InlineData(WorkflowDispatchStatus.Cancelled)]
    [InlineData(WorkflowDispatchStatus.DispatchFailed)]
    public void ParentResumePayload_rejects_child_outputs_unless_completed(WorkflowDispatchStatus status)
    {
        var identity = new WorkflowDispatchIdentity("parent-1", "activity-1");
        var result = status switch
        {
            WorkflowDispatchStatus.Faulted => new DispatchWorkflowResult(identity.ChildWorkflowExecutionId, status,
                diagnosticMetadata: new Dictionary<string, string>
                {
                    [DispatchWorkflowDiagnostics.CodeKey] = DispatchWorkflowDiagnostics.FaultedCode,
                    [DispatchWorkflowDiagnostics.CategoryKey] = DispatchWorkflowDiagnostics.Category,
                    [DispatchWorkflowDiagnostics.SummaryKey] = DispatchWorkflowDiagnostics.FaultedSummary,
                    [DispatchWorkflowDiagnostics.IncidentCountKey] = "1",
                    [DispatchWorkflowDiagnostics.IncidentIdsTruncatedKey] = "false",
                    ["incidentId.000"] = "incident-a"
                }),
            WorkflowDispatchStatus.Cancelled => new DispatchWorkflowResult(identity.ChildWorkflowExecutionId, status,
                diagnosticMetadata: new Dictionary<string, string>
                {
                    [DispatchWorkflowDiagnostics.CodeKey] = DispatchWorkflowDiagnostics.CancelledCode,
                    [DispatchWorkflowDiagnostics.CategoryKey] = DispatchWorkflowDiagnostics.Category,
                    [DispatchWorkflowDiagnostics.SummaryKey] = DispatchWorkflowDiagnostics.CancelledSummary
                }),
            _ => new DispatchWorkflowResult(identity.ChildWorkflowExecutionId, status,
                diagnosticMetadata: DispatchFailedDiagnostics(identity.DeliveryIncidentId(0)))
        };
        var output = System.Text.Json.JsonDocument.Parse("{\"Decision\":\"approved\"}").RootElement;

        WorkflowDispatchParentResumePayload Create(System.Text.Json.JsonElement? value, IReadOnlyList<string>? withheld) => new(
            identity.DispatchId, "parent-1", "activity-1", identity.ChildWorkflowExecutionId, identity.WaitBookmarkId,
            DispatchWorkflowConstants.WaitStimulusType, identity.WaitStimulusHash, result, value, withheld);

        Assert.Throws<ArgumentException>(() => Create(output, null));
        Assert.Throws<ArgumentException>(() => Create(null, []));
        Assert.Null(Create(null, null).Output);
    }

    [Fact]
    public void ParentResumePayload_requires_a_completed_childs_output_object_and_sorts_withheld_names()
    {
        var identity = new WorkflowDispatchIdentity("parent-1", "activity-1");
        var result = new DispatchWorkflowResult(identity.ChildWorkflowExecutionId, WorkflowDispatchStatus.Completed);
        WorkflowDispatchParentResumePayload Create(System.Text.Json.JsonElement? value, IReadOnlyList<string>? withheld) => new(
            identity.DispatchId, "parent-1", "activity-1", identity.ChildWorkflowExecutionId, identity.WaitBookmarkId,
            DispatchWorkflowConstants.WaitStimulusType, identity.WaitStimulusHash, result, value, withheld);

        Assert.Throws<ArgumentException>(() => Create(null, []));
        Assert.Throws<ArgumentException>(() => Create(System.Text.Json.JsonDocument.Parse("{}").RootElement, null));
        Assert.Throws<ArgumentException>(() => Create(System.Text.Json.JsonDocument.Parse("[]").RootElement, []));

        var payload = Create(System.Text.Json.JsonDocument.Parse("{}").RootElement, ["token", "Secret", "apiKey"]);
        Assert.Equal(new[] { "Secret", "apiKey", "token" }, payload.WithheldOutputs);
    }

    [Fact]
    public void DispatchFailedResult_RejectsNoncanonicalOrRawDiagnostics()
    {
        var raw = DispatchFailedDiagnostics("incident-1")
            .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        raw["exception"] = "secret provider reason";
        Assert.Throws<ArgumentException>(() => new DispatchWorkflowResult(
            "child-1",
            WorkflowDispatchStatus.DispatchFailed,
            diagnosticMetadata: raw));
    }

    private static IReadOnlyDictionary<string, string> DispatchFailedDiagnostics(string incidentId) =>
        new Dictionary<string, string>
        {
            [DispatchWorkflowDiagnostics.CodeKey] = DispatchWorkflowDiagnostics.DispatchFailedCode,
            [DispatchWorkflowDiagnostics.CategoryKey] = DispatchWorkflowDiagnostics.DeliveryCategory,
            [DispatchWorkflowDiagnostics.SummaryKey] = DispatchWorkflowDiagnostics.DispatchFailedSummary,
            [DispatchWorkflowDiagnostics.DeliveryIncidentIdKey] = incidentId
        };

    private static void AssertFeatureCanBeSpecialized(Type featureType)
    {
        Assert.False(featureType.IsSealed);
        var configureServices = Assert.Single(
            featureType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly),
            method => method.Name == "ConfigureServices");
        Assert.True(configureServices.IsVirtual);
        Assert.False(configureServices.IsFinal);
    }

    private static int InputOrder(string name) => name switch
    {
        nameof(Activity.WorkflowDefinitionId) => 0,
        nameof(Activity.Inputs) => 1,
        nameof(Activity.WaitForCompletion) => 2,
        nameof(Activity.CancelChildOnParentCancellation) => 3,
        nameof(Activity.CorrelationId) => 4,
        _ => int.MaxValue
    };
}
