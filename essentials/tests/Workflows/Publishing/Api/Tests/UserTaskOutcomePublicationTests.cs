using System.Text.Json;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Activities.Http.Activities;
using Elsa.Activities.Scripting.Activities;
using Elsa.Events;
using Elsa.Expressions.Core.Models;
using Elsa.Serialization.Core;
using Elsa.Serialization.Testing;
using Elsa.Tasks.Core;
using Elsa.UserTasks;
using Elsa.Workflows.Design.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using static Elsa.Workflows.Publishing.Api.Tests.SecretBindingCompilerFixture;
namespace Elsa.Workflows.Publishing.Api.Tests;
public sealed class UserTaskOutcomePublicationTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Optional_value_outcomes_preserve_existing_done_path(bool script, bool explicitNull)
    {
        var activityType = script ? typeof(RunJavaScript) : typeof(SendHttpRequest);
        var key = script ? "script" : nameof(SendHttpRequest.Url);
        var value = script ? "return 1;" : "https://example.invalid/";
        var inputs = new List<ArgumentState> { new(key, ArgumentValue.FromClr(JsonSerializer.SerializeToElement(value), "Literal"), null, null, null, null) };
        if (explicitNull) inputs.Add(new(script ? RunJavaScript.PossibleOutcomesInputKey : nameof(SendHttpRequest.ExpectedStatusCodes), ArgumentValue.FromClr(JsonSerializer.SerializeToElement((object?)null), "Literal"), null, null, null, null));
        var executable = await CompileAsync(Node(activityType, inputs.ToArray()), [activityType], includeDeclaredInputDefaults: true);
        Assert.Contains("Done", executable.RootActivity.ActivityContract!.Outcomes);
    }

    [Fact]
    public async Task Unedited_catalog_defaults_pin_arrays_and_an_object_instead_of_JSON_text()
    {
        var version = await RegisteredUserTaskVersion();
        var authoredDefaults = new[] { nameof(CreateUserTask.Actions), nameof(CreateUserTask.OptionalFormActions), nameof(CreateUserTask.Prefill) }
            .Select(key =>
            {
                var declaration = version.Inputs.Single(input => input.ReferenceKey == key);
                return new ArgumentState(key, ArgumentValue.FromClr(declaration.DefaultValue!.Value, declaration.DefaultSyntax!), null, null, null, null);
            }).ToArray();
        var executable = await CompileAsync(new ActivityNode(NodeId, version.Id, authoredDefaults, []), [], otherVersions: [version]);
        var bindings = executable.RootActivity.InputBindings;
        Assert.Equal(JsonValueKind.Array, bindings[nameof(CreateUserTask.Actions)].LiteralValue!.Value.ValueKind);
        Assert.Equal(2, bindings[nameof(CreateUserTask.Actions)].LiteralValue!.Value.GetArrayLength());
        Assert.Equal(0, bindings[nameof(CreateUserTask.OptionalFormActions)].LiteralValue!.Value.GetArrayLength());
        Assert.Equal(JsonValueKind.Object, bindings[nameof(CreateUserTask.Prefill)].LiteralValue!.Value.ValueKind);
    }

    [Fact]
    public async Task Dynamic_action_names_are_refused_before_a_task_can_open()
    {
        var version = await RegisteredUserTaskVersion();
        var actions = new ArgumentState(nameof(CreateUserTask.Actions),
            ArgumentValue.FromClr(JsonSerializer.SerializeToElement("[\"Approve\"]"), "JavaScript"), null, null, null, null);
        var node = new ActivityNode(NodeId, version.Id, [actions], []);
        var failure = await Assert.ThrowsAnyAsync<ArgumentException>(() => CompileAsync(node, [], otherVersions: [version]));
        Assert.Contains("authored literal", failure.Message);
    }
    [Fact]
    public async Task Literal_action_names_are_pinned_to_the_executable_contract()
    {
        var version = await RegisteredUserTaskVersion();
        var actions = new ArgumentState(nameof(CreateUserTask.Actions),
            ArgumentValue.FromClr(JsonSerializer.SerializeToElement(new[] { "Approve", "Request More Info" }), "Literal"), null, null, null, null);
        var node = new ActivityNode(NodeId, version.Id, [actions], []);
        var executable = await CompileAsync(node, [], otherVersions: [version]);
        Assert.Contains("Approve", executable.RootActivity.ActivityContract!.Outcomes);
        Assert.Contains("Request More Info", executable.RootActivity.ActivityContract!.Outcomes);
        Assert.DoesNotContain("Done", executable.RootActivity.ActivityContract!.Outcomes);
    }

    private static async Task<ActivityDefinitionVersion> RegisteredUserTaskVersion()
    {
        var services = SerializationServices.Compose();
        new EventsFeature().ConfigureServices(services);
        new UserTasksRuntimeFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        foreach (var task in scope.ServiceProvider.GetServices<IStartupTask>())
            await task.ExecuteAsync(CancellationToken.None);

        var scanner = new ClrAssemblyScanner(new ActivityTypeVersionResolver(), new ActivityTypeCategoryResolver(),
            NullLogger<ClrAssemblyScanner>.Instance);
        var options = Options.Create(new ClrReconciliationOptions
        {
            RegisteredClrVersions = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [CreateUserTask.ActivityType] = "2.0.2"
            }
        });
        var registry = scope.ServiceProvider.GetRequiredService<Elsa.Activities.IActivityRegistry>();
        var source = new ClrActivityReconciliationSource(scanner, new ActivityTypeCategoryResolver(), options, activityRegistry: registry);
        var entry = Assert.Single(await source.Read(CancellationToken.None), item => item.ActivityTypeKey == CreateUserTask.ActivityType);
        Assert.Equal(ClrAssemblyScanner.ProviderKey, entry.ProviderKey);
        Assert.Equal("elsa.activity-registry", entry.ConsumerKey);
        Assert.Equal("Create User Task", entry.DisplayName);
        Assert.Equal("User Tasks", entry.Category);
        var assignee = Assert.Single(entry.Inputs, input => input.ReferenceKey == nameof(CreateUserTask.AssigneeId));
        Assert.Equal("Assignee ID", assignee.DisplayName);
        Assert.Equal("user-task-user", assignee.UiHint);

        var definitionId = ActivityCatalogStableIds.DefinitionId(entry.ActivityTypeKey)!;
        return new ActivityDefinitionVersion(entry.Version, definitionId, executionType: entry.ExecutionType)
        {
            Id = ActivityCatalogStableIds.VersionId(entry.ActivityTypeKey, entry.Version)!,
            Definition = new ActivityDefinition { Id = definitionId, ActivityTypeKey = entry.ActivityTypeKey, Category = entry.Category },
            ProviderKey = entry.ProviderKey,
            ProviderSchemaVersion = entry.ProviderSchemaVersion,
            ConsumerKey = entry.ConsumerKey,
            ConsumerSchemaVersion = entry.ConsumerSchemaVersion,
            DescriptorPayload = scope.ServiceProvider.GetRequiredService<IPayloadSerializer>().SerializeToElement(entry.Descriptor),
            Inputs = entry.Inputs,
            Outputs = entry.Outputs,
            DesignFacets = entry.DesignFacets
        };
    }
}
