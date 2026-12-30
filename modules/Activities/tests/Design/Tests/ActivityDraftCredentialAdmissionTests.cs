using System.Text.Json;
using Elsa.Activities.Design.Api.Drafts;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Services;
using Elsa.Activities.Graph.Design.Services;
using Elsa.Activities.Sequence;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Validations;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using SequenceActivity = Elsa.Activities.Sequence.Activities.Sequence;

namespace Elsa.Activities.Design.Tests;

/// <summary>The admission over the real graph provider, Sequence structure and credential rule.</summary>
public sealed class ActivityDraftCredentialAdmissionTests
{
    private const string Secret = "made-up-token";
    private const string Header = $$"""{"referenceKey":"headers","value":{"expressionType":"Literal","value":{"Authorization":"{{Secret}}"} } }""";

    [Theory]
    [InlineData("[]")]
    [InlineData("""[{"unfinished":true}]""")]
    public async Task A_credential_header_on_a_nested_activity_is_refused_without_its_value(string outcomeMappings)
    {
        var refusal = await Assert.ThrowsAsync<ActivityAuthoringException>(() => AdmitAsync(Child(Header), outcomeMappings));

        Assert.Contains("(Authorization)", refusal.Message, StringComparison.Ordinal);
        var location = Assert.Single(refusal.Diagnostics).Location!;
        Assert.Equal(("headers", "request"), (location.ReferenceKey, Assert.Single(location.NodeOrigin!).Id));
        Assert.DoesNotContain(Secret, refusal + JsonSerializer.Serialize(refusal.Diagnostics), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData($$"""{"nodeId":"request","activityVersionId":"request-version","inputs":[{"referenceKey":"headers","value":"{{Secret}}"}],"outputs":[]}""")]
    [InlineData("""{"nodeId":"set","activityVersionId":"set-version","inputs":[],"outputs":[],"intrinsic":{"kind":"set"}}""")]
    [InlineData("""{"nodeId":"request","activityVersionId":"request-version","inputs":[]}""")]
    public async Task A_nested_activity_that_cannot_be_checked_is_refused_without_its_content(string child)
    {
        var refusal = await Assert.ThrowsAsync<ActivityAuthoringException>(() => AdmitAsync(child));

        Assert.Equal("activity.draft.refused", refusal.ErrorCode);
        Assert.DoesNotContain(Secret, refusal.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("""{"referenceKey":"headers","value":{"expressionType":"Literal","value":{"Accept":"text/plain"}}}""")]
    public async Task An_unfinished_draft_without_a_credential_is_admitted(string input) =>
        await AdmitAsync(Child(input), """[{"unfinished":true}]""");

    private static string Child(string inputs) =>
        $$"""{"nodeId":"request","activityVersionId":"request-version","inputs":[{{inputs}}],"outputs":[]}""";

    private static async Task AdmitAsync(string child, string outcomeMappings = "[]")
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IActivityDefinitionLookup, Catalog>();
        new WorkflowDesignValidationsFeature().ConfigureServices(services);
        new ActivitiesSequenceFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var graph = new GraphActivityProvider(
            scope.ServiceProvider.GetRequiredService<IActivityStructureService>(),
            new ActivityContractAuthoringValidator(new Capabilities()));
        var payload = JsonSerializer.Deserialize<JsonElement>($$"""
            {"rootActivity":{"nodeId":"root","activityVersionId":"sequence-version","inputs":[],"outputs":[],
              "structure":{"kind":"{{SequenceActivity.StructureKind}}","schemaVersion":"{{SequenceActivity.StructureSchemaVersion}}","payload":{"activities":[{{child}}]} } },
             "variables":[],"outputMappings":[],"outcomeMappings":{{outcomeMappings}}}
            """);

        await new ActivityDraftCredentialAdmission([graph], scope.ServiceProvider.GetRequiredService<ICredentialLiteralValidator>()).AdmitAsync(
            new("ActivityDraft", "draft"),
            new(new("1", [], [], []), new(GraphActivityProvider.Key, "2", payload), new Dictionary<string, string>()),
            CancellationToken.None);
    }

    private sealed class Capabilities : IActivityContractCapabilityCatalog
    {
        public IReadOnlyCollection<ActivityContractTypeCapability> Types => [];
    }

    private sealed class Catalog : IActivityDefinitionLookup
    {
        private static readonly IActivityDefinitionVersion Request = new ActivityDefinitionVersionModel(
            "request-version", "1.0.0", "request-definition", "native", "1", "native", "1", JsonSerializer.SerializeToElement(new { }), "Test", "test",
            new ActivityDefinitionModel("request-definition", "Request", "Test", "Request", null),
            [new InputDefinition("headers", "Headers", new("String", CollectionKind.Dictionary), null, "Headers", null, true) { CredentialKeys = ["Authorization"] }],
            [], [], ActivityExecutionType.Action, "hash");

        public Task<IActivityDefinitionVersion?> FindVersion(string versionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(versionId == Request.Id ? Request : null);

        public Task<IActivityDefinitionVersion> GetVersion(string versionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IActivityDefinition> GetDefinition(string idOrActivityTypeKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IEnumerable<IActivityDefinition>> ListDefinitions(string? id = null, string? category = null, string? searchTerm = null, string? displayName = null,
            string? description = null, bool? tenantAgnostic = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IEnumerable<ActivityDefinitionVersionSummary>> ListVersions(string definitionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
