using Elsa.Activities.Design.Api.Contracts;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using System.Text.Json;
using Elsa.Activities.Design.Api.Commands;
using Elsa.Activities.Design.Api.Services;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Services;
using Elsa.Activities.Design.Persistence.Core.Contracts;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Activities.Design.Tests.Fixtures;
using Elsa.Primitives.Contracts;
using Elsa.Primitives.Exceptions;
using Microsoft.Extensions.Options;
using Xunit;
using Microsoft.Extensions.Time.Testing;

namespace Elsa.Activities.Design.Tests;

public sealed class ReusableActivityDraftCommandTests
{
    [Theory]
    [InlineData(false, "validated")]
    [InlineData(true, "invalid")]
    public async Task Candidate_validation_uses_normal_validator_without_writing_resource_or_validation_receipt(bool invalid, string state)
    {
        ActivityDraftValidationRequest? validated = null;
        var harness = new Harness(invalidValidation: invalid, candidateCatalog: new(), candidateValidation: value => validated = value);
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);
        var draft = await harness.Service.GetDraftViewAsync(created.Draft.DraftId, default);
        var result = await harness.Service.ValidateCandidateAsync(new(draft.DraftId, draft.Revision, draft.Contract,
            Harness.Manifest("{\"candidate\":true}"), draft.Layout), default);
        Assert.Equal(state, result.State);
        Assert.NotNull(validated);
        Assert.True(validated.State.Provider.Payload.GetProperty("candidate").GetBoolean());
        var after = await harness.Service.GetDraftViewAsync(draft.DraftId, default);
        Assert.Equal(draft.Revision, after.Revision);
        Assert.Equal(draft.Provider.Payload!.Value.GetRawText(), after.Provider.Payload!.Value.GetRawText());
        Assert.Null(after.Validation);
    }

    [Theory]
    [InlineData("catalog", "stale")]
    [InlineData("permission", "denied")]
    public async Task Candidate_validation_rechecks_authority_after_the_normal_validator(string change, string state)
    {
        var catalog = new CandidateCatalog();
        Harness? harness = null;
        harness = new Harness(candidateCatalog: catalog, candidateValidation: _ => {
            if (change == "permission") harness!.RevokeManagement();
            else catalog.Entries = [new("other", "other", "1", "Other", null, null, true, null, [])];
        });
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);
        var draft = await harness.Service.GetDraftViewAsync(created.Draft.DraftId, default);
        var result = await harness.Service.ValidateCandidateAsync(new(draft.DraftId, draft.Revision, draft.Contract, Harness.Manifest("{}"), draft.Layout), default);
        Assert.Equal(state, result.State);
        Assert.Null(result.Validation);
        Assert.Null((await harness.Service.GetDraftViewAsync(draft.DraftId, default)).Validation);
    }

    [Theory]
    [InlineData(null, "invalid")]
    [InlineData("hidden-version", "denied")]
    [InlineData("permission", "denied")]
    [InlineData("catalog", "stale")]
    public async Task Expected_projection_rejection_returns_normal_diagnostics_only_after_authority_checks(string? change, string state)
    {
        var catalog = new CandidateCatalog();
        Harness? harness = null;
        harness = new Harness(invalidValidation: true, candidateCatalog: catalog,
            candidateProjector: new RejectedCandidateProjector(change == "hidden-version"),
            candidateValidation: _ => {
                if (change == "permission") harness!.RevokeManagement();
                if (change == "catalog") catalog.Entries = [new("other", "other", "1", "Other", null, null, true, null, [])];
            });
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);
        var draft = await harness.Service.GetDraftViewAsync(created.Draft.DraftId, default);
        var result = await harness.Service.ValidateCandidateAsync(new(draft.DraftId, draft.Revision, draft.Contract,
            Harness.Manifest("{}"), draft.Layout), default);
        Assert.Equal(state, result.State);
        if (state == "invalid") Assert.Equal("activity.test.invalid", Assert.Single(result.Validation!.Diagnostics).Code);
        else Assert.Null(result.Validation);
        Assert.Null((await harness.Service.GetDraftViewAsync(draft.DraftId, default)).Validation);
    }

    [Fact]
    public async Task Candidate_validation_refuses_a_source_owned_draft_before_the_normal_validator()
    {
        var calls = 0;
        var harness = new Harness(candidateCatalog: new(), candidateValidation: _ => calls++);
        var source = await harness.SeedDefinitionAsync(ActivityContentAuthorityKind.ProviderSource);
        var draft = Assert.Single(await ((IActivityDefinitionDraftStore)harness.Stores).ListByDefinitionAsync(source.DefinitionId, default));
        var view = await harness.Service.GetDraftViewAsync(draft.Id, default);
        var failure = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Service.ValidateCandidateAsync(new(view.DraftId, view.Revision, view.Contract, Harness.Manifest("{}"), view.Layout), default));
        Assert.Equal(0, calls);
        Assert.Equal(409, failure.StatusCode);
    }

    [Fact]
    public async Task Node_presentation_survives_omitted_replacement_and_conflict_copy_but_explicit_empty_clears_it()
    {
        var harness = new Harness();
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand() with
        {
            ActivityPresentation = new([new("root", "  Review order  ", "  Human review.  ")])
        }, default);
        var draft = await harness.Service.GetDraftViewAsync(created.Draft.DraftId, default);
        Assert.Equal("Review order", Assert.Single(draft.ActivityPresentation).DisplayName);

        var replace = new ReplaceReusableActivityDraft(draft.DraftId, draft.Revision, draft.Contract,
            new(draft.Provider.ProviderKey, draft.Provider.SchemaVersion, draft.Provider.Payload!.Value), draft.Layout);
        var preserved = await harness.Service.ReplaceDraftAsync(replace, default);
        Assert.Equal(draft.ActivityPresentation, preserved.ActivityPresentation);
        await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Service.ReplaceDraftAsync(replace with { ActivityPresentation = new([]) }, default));
        Assert.Equal(draft.ActivityPresentation, (await harness.Service.GetDraftViewAsync(draft.DraftId, default)).ActivityPresentation);

        var copy = await harness.Service.CreateConflictCopyAsync(new(draft.DraftId, preserved.Revision, preserved.Contract,
            replace.Provider, preserved.Layout), default);
        Assert.Equal(preserved.ActivityPresentation, copy.ActivityPresentation);
        var cleared = await harness.Service.ReplaceDraftAsync(replace with { ExpectedRevision = preserved.Revision, ActivityPresentation = new([]) }, default);
        Assert.Empty(cleared.ActivityPresentation);
        Assert.Single((await harness.Service.GetDraftViewAsync(copy.DraftId, default)).ActivityPresentation);
    }

    [Fact]
    public async Task Create_definition_persists_design_authority_and_initial_draft_atomically()
    {
        var harness = new Harness();

        var result = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);

        Assert.Equal("tenant-a", result.Definition.TenantId);
        Assert.Equal(ActivityContentAuthorityKind.Design, result.Definition.ContentAuthority.Kind);
        Assert.Equal("elsa.user.calculate", result.Definition.ActivityTypeKey);
        Assert.Equal(1, result.Draft.Revision);
        Assert.Single(harness.Stores.Definitions);
        Assert.Single(await ((IActivityDefinitionDraftStore)harness.Stores).ListByDefinitionAsync(result.Definition.DefinitionId));
        Assert.NotNull(await harness.Stores.FindDraftLayoutAsync(result.Draft.DraftId));
    }

    [Fact]
    public async Task Create_definition_persists_the_exact_normalized_activity_type_key_override()
    {
        var harness = new Harness();
        var command = harness.CreateDefinitionCommand() with
        {
            ActivityTypeKey = "  ELSA.USER.Invoice-Evaluator.Custom  "
        };

        var result = await harness.Service.CreateDefinitionAsync(command, default);

        Assert.Equal("elsa.user.invoice-evaluator.custom", result.Definition.ActivityTypeKey);
        Assert.Equal("elsa.user.invoice-evaluator.custom", Assert.Single(harness.Stores.Definitions).ActivityTypeKey);
    }

    [Fact]
    public async Task Create_definition_rejects_an_invalid_activity_type_key_override_without_writes()
    {
        var harness = new Harness();
        var command = harness.CreateDefinitionCommand() with { ActivityTypeKey = "elsa.other.invoice-evaluator.custom" };

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Service.CreateDefinitionAsync(command, default));

        Assert.Equal(400, exception.StatusCode);
        Assert.Equal("activity.definition.key-invalid", exception.ErrorCode);
        Assert.Empty(harness.Stores.Definitions);
    }

    [Fact]
    public async Task Create_definition_rejects_an_override_when_the_active_key_policy_disallows_it()
    {
        var policy = new NonOverridableActivityTypeKeyPolicy();
        var harness = new Harness(typeKeyPolicy: policy);
        var command = harness.CreateDefinitionCommand() with { ActivityTypeKey = "elsa.user.invoice-evaluator.custom" };

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Service.CreateDefinitionAsync(command, default));

        Assert.Equal(400, exception.StatusCode);
        Assert.Equal("activity.request.invalid", exception.ErrorCode);
        Assert.Equal(0, policy.NormalizeCalls);
        Assert.Empty(harness.Stores.Definitions);
    }

    [Fact]
    public async Task Create_definition_reports_the_existing_safe_conflict_without_suffixing_an_overridden_key()
    {
        var harness = new Harness();
        var command = harness.CreateDefinitionCommand() with { ActivityTypeKey = "elsa.user.invoice-evaluator.custom" };
        await harness.Service.CreateDefinitionAsync(command, default);

        var collision = command with { ActivityTypeKey = "  ELSA.USER.Invoice-Evaluator.Custom  " };
        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Service.CreateDefinitionAsync(collision, default));

        Assert.Equal(409, exception.StatusCode);
        Assert.Equal("activity.definition.key-conflict", exception.ErrorCode);
        Assert.Equal("elsa.user.invoice-evaluator.custom", Assert.Single(harness.Stores.Definitions).ActivityTypeKey);
    }

    [Fact]
    public async Task Create_definition_rejects_contract_types_outside_capability_catalog_without_writes()
    {
        var harness = new Harness();
        var contract = new ActivityContract(
            "1",
            [new("order", "Order", new("acme.order", Elsa.Primitives.Models.CollectionKind.Single), true, false, null, "elsa.json")],
            [],
            []);
        var command = harness.CreateDefinitionCommand() with { Contract = contract.ToView() };

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Service.CreateDefinitionAsync(command, default));

        Assert.Equal(422, exception.StatusCode);
        Assert.Equal("activity.contract.capability-rejected", exception.ErrorCode);
        Assert.Contains(exception.Diagnostics, x => x.Code == "activity.contract.type-unavailable");
        Assert.Empty(harness.Stores.Definitions);
    }

    [Fact]
    public async Task Update_definition_replaces_only_presentation_metadata()
    {
        var harness = new Harness();
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);
        var before = Assert.Single(harness.Stores.Definitions);

        var result = await harness.Service.UpdateDefinitionAsync(new(
            created.Definition.DefinitionId,
            "Finance",
            "Calculate invoice total",
            "Updated description"), default);

        var persisted = Assert.Single(harness.Stores.Definitions);
        Assert.Equal("Finance", result.Category);
        Assert.Equal("Calculate invoice total", result.DisplayName);
        Assert.Equal("Updated description", result.Description);
        Assert.Equal(before.ActivityTypeKey, persisted.ActivityTypeKey);
        Assert.Equal(before.TenantId, persisted.TenantId);
        Assert.Equal(created.Definition.ContentAuthority, result.ContentAuthority);
        Assert.Equal(created.Definition.HeadVersionId, result.HeadVersionId);
        var unchangedDraft = Assert.Single(await ((IActivityDefinitionDraftStore)harness.Stores).ListByDefinitionAsync(created.Definition.DefinitionId));
        Assert.Equal(created.Draft.DraftId, unchangedDraft.Id);
        Assert.Equal(created.Draft.Revision, unchangedDraft.Revision);
    }

    [Theory]
    [InlineData("", "Display")]
    [InlineData("   ", "Display")]
    [InlineData("Category", "")]
    [InlineData("Category", "   ")]
    public async Task Update_definition_rejects_blank_required_presentation_metadata(string category, string displayName)
    {
        var harness = new Harness();
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() =>
            harness.Service.UpdateDefinitionAsync(new(created.Definition.DefinitionId, category, displayName, null), default));

        Assert.Equal(400, exception.StatusCode);
        Assert.Equal("activity.request.invalid", exception.ErrorCode);
        Assert.Equal("Orders", Assert.Single(harness.Stores.Definitions).Category);
    }

    [Fact]
    public async Task Update_definition_requires_design_authority()
    {
        var harness = new Harness();
        var source = await harness.SeedDefinitionAsync(ActivityContentAuthorityKind.ProviderSource);

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() =>
            harness.Service.UpdateDefinitionAsync(new(source.DefinitionId, "Updated", "Updated", null), default));

        Assert.Equal(409, exception.StatusCode);
        Assert.Equal("activity.definition.content-authority", exception.ErrorCode);
        Assert.Equal("Seed", harness.Stores.Definitions.Single(x => x.Id == source.DefinitionId).Category);
    }

    [Fact]
    public async Task Update_definition_requires_tenant_visibility()
    {
        var stores = new InMemoryReusableActivityStores();
        var owner = new Harness(tenantId: "tenant-owner", stores: stores);
        var caller = new Harness(tenantId: "tenant-caller", stores: stores);
        var source = await owner.SeedDefinitionAsync(ActivityContentAuthorityKind.Design);

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() =>
            caller.Service.UpdateDefinitionAsync(new(source.DefinitionId, "Updated", "Updated", null), default));

        Assert.Equal(403, exception.StatusCode);
        Assert.Equal("activity.tenant.reference-denied", exception.ErrorCode);
        Assert.Equal("Seed", stores.Definitions.Single(x => x.Id == source.DefinitionId).Category);
    }

    [Fact]
    public async Task Definition_key_uniqueness_is_tenant_scoped_and_global_authoring_is_explicit()
    {
        var stores = new InMemoryReusableActivityStores();
        var tenantA = new Harness(tenantId: "tenant-a", stores: stores);
        var tenantB = new Harness(tenantId: "tenant-b", stores: stores);
        var global = new Harness(tenantId: null, stores: stores);

        const string activityTypeKey = "elsa.user.shared-activity.custom";
        var first = await tenantA.Service.CreateDefinitionAsync(tenantA.CreateDefinitionCommand() with { ActivityTypeKey = activityTypeKey }, default);
        var second = await tenantB.Service.CreateDefinitionAsync(tenantB.CreateDefinitionCommand() with { ActivityTypeKey = activityTypeKey }, default);
        Assert.Equal("tenant-a", first.Definition.TenantId);
        Assert.Equal("tenant-b", second.Definition.TenantId);
        Assert.All([first, second], result => Assert.Equal(activityTypeKey, result.Definition.ActivityTypeKey));

        // A tenant also sees the global activities, so a key names one activity across the two.
        const string globalKey = "elsa.user.global-activity";
        var globalResult = await global.Service.CreateDefinitionAsync(global.CreateDefinitionCommand() with { ActivityTypeKey = globalKey }, default);
        Assert.Null(globalResult.Definition.TenantId);
        await AssertKeyConflict(global, activityTypeKey);
        await AssertKeyConflict(tenantA, globalKey);
        Assert.Equal(3, stores.Definitions.Count);

        static async Task AssertKeyConflict(Harness harness, string key)
        {
            var command = harness.CreateDefinitionCommand() with { ActivityTypeKey = key };
            var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Service.CreateDefinitionAsync(command, default));
            Assert.Equal("activity.definition.key-conflict", exception.ErrorCode);
        }
    }

    [Fact]
    public async Task A_display_name_whose_key_is_taken_is_refused_and_a_rename_keeps_the_key()
    {
        var harness = new Harness();
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand() with { DisplayName = "Send Mail" }, default);

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() =>
            harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand() with { DisplayName = "Send mail!" }, default));
        var renamed = await harness.Service.UpdateDefinitionAsync(
            new(created.Definition.DefinitionId, "Custom", "Notify customer", null), default);

        Assert.Equal(409, exception.StatusCode);
        Assert.Equal("activity.definition.key-conflict", exception.ErrorCode);
        Assert.Equal("An activity with the type key 'elsa.user.send-mail' already exists. Choose another display name or type key.", exception.Message);
        Assert.Equal("Notify customer", renamed.DisplayName);
        Assert.Equal("elsa.user.send-mail", renamed.ActivityTypeKey);
    }

    [Fact]
    public async Task A_fork_whose_display_name_gives_a_taken_key_is_refused_at_preview()
    {
        var harness = new Harness();
        await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand() with { DisplayName = "Forked" }, default);

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(harness.PreviewForkAsync);

        Assert.Equal("activity.definition.key-conflict", exception.ErrorCode);
    }

    [Fact]
    public async Task Draft_read_omits_provider_payload_without_provider_author_permission()
    {
        var harness = new Harness(canReadProviderPayload: false);
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);

        var view = await harness.Service.GetDraftViewAsync(created.Draft.DraftId, default);
        var persisted = await ((IActivityDefinitionDraftStore)harness.Stores).FindAsync(created.Draft.DraftId);

        Assert.Null(view.Provider.Payload);
        Assert.Equal(42, persisted!.State.Provider.Payload.GetProperty("secret").GetInt32());
    }

    [Fact]
    public async Task Hidden_draft_and_version_reads_are_indistinguishable_from_missing_resources()
    {
        var stores = new InMemoryReusableActivityStores();
        var owner = new Harness(tenantId: "tenant-owner", stores: stores);
        var caller = new Harness(tenantId: "tenant-caller", stores: stores);
        var seeded = await owner.SeedDefinitionAsync(ActivityContentAuthorityKind.Design);
        var draft = Assert.Single(await ((IActivityDefinitionDraftStore)stores).ListByDefinitionAsync(seeded.DefinitionId));
        owner.SeedVersion(seeded.DefinitionId, "version-hidden", Harness.Manifest("{}"), Harness.Contract());

        var hiddenDraft = await Assert.ThrowsAsync<ActivityAuthoringException>(() => caller.Service.GetDraftViewAsync(draft.Id, default));
        var missingDraft = await Assert.ThrowsAsync<ActivityAuthoringException>(() => caller.Service.GetDraftViewAsync("missing-draft", default));
        var hiddenVersion = await Assert.ThrowsAsync<ActivityAuthoringException>(() => caller.Service.GetVersionAsync("version-hidden", default));
        var missingVersion = await Assert.ThrowsAsync<ActivityAuthoringException>(() => caller.Service.GetVersionAsync("missing-version", default));

        Assert.Equal((missingDraft.StatusCode, missingDraft.ErrorCode, missingDraft.Title, missingDraft.Message),
            (hiddenDraft.StatusCode, hiddenDraft.ErrorCode, hiddenDraft.Title, hiddenDraft.Message));
        Assert.Equal((missingVersion.StatusCode, missingVersion.ErrorCode, missingVersion.Title, missingVersion.Message),
            (hiddenVersion.StatusCode, hiddenVersion.ErrorCode, hiddenVersion.Title, hiddenVersion.Message));
    }

    [Fact]
    public async Task Immutable_style_draft_read_preserves_unavailable_historical_type_facts()
    {
        var historicalContract = new ActivityContract(
            "legacy-contract",
            [new("legacy", "Legacy", new("retired.alias", Elsa.Primitives.Models.CollectionKind.HashSet), false, true, null, "retired.driver")],
            [],
            []);
        var harness = new Harness();
        var seeded = await harness.SeedDefinitionAsync(ActivityContentAuthorityKind.Design, contract: historicalContract);
        var draft = Assert.Single(await ((IActivityDefinitionDraftStore)harness.Stores).ListByDefinitionAsync(seeded.DefinitionId));

        var view = await harness.Service.GetDraftViewAsync(draft.Id, default);

        var input = Assert.Single(view.Contract.Inputs);
        Assert.Equal("retired.alias", input.Type.Alias);
        Assert.Equal("HashSet", input.Type.CollectionKind);
        Assert.Equal("retired.driver", input.StorageDriverKey);
    }

    [Fact]
    public async Task Replace_is_full_state_atomic_and_stale_revision_has_safe_metadata()
    {
        var harness = new Harness();
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);
        var draftId = created.Draft.DraftId;
        var replacementProvider = Harness.Manifest("{\"replacement\":true}");
        var replacementLayout = new[] { new ActivityLayoutRecord("root", Harness.Json("{\"x\":10}")) };

        var replaced = await harness.Service.ReplaceDraftAsync(
            new(draftId, 1, Harness.Contract("replacement").ToView(), replacementProvider, replacementLayout, "Review candidate"),
            default);
        var stale = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Service.ReplaceDraftAsync(
            new(draftId, 1, Harness.Contract("stale").ToView(), Harness.Manifest("{}"), []),
            default));

        Assert.Equal(2, replaced.Revision);
        Assert.Equal("replacement", replaced.Contract.ContractSchemaVersion);
        Assert.Equal("Review candidate", replaced.PresentationLabel);
        Assert.Equal("activity.draft.stale-revision", stale.ErrorCode);
        Assert.Equal(2, stale.Recovery?.CurrentRevision);
        Assert.Equal("activity-draft-conflict-copies", stale.Recovery?.Relation);
        Assert.Equal($"design/activities/drafts/{draftId}/conflict-copies", stale.Recovery?.Href);
        var diagnostic = Assert.Single(stale.Diagnostics);
        Assert.Equal("1", diagnostic.Metadata!["expectedRevision"]);
        Assert.Equal("2", diagnostic.Metadata["actualRevision"]);
        var persisted = await harness.Service.GetDraftViewAsync(draftId, default);
        Assert.Equal("replacement", persisted.Contract.ContractSchemaVersion);
        Assert.Equal("Review candidate", persisted.PresentationLabel);
        Assert.Equal(10, persisted.Layout[0].Data.GetProperty("x").GetInt32());
    }

    [Fact]
    public async Task Conflict_copy_uses_submitted_full_state_preserves_server_lineage_and_rechecks_source_revision()
    {
        var harness = new Harness(capabilityCatalog: new NullableStringCapabilityCatalog());
        var seeded = await harness.SeedDefinitionAsync(
            ActivityContentAuthorityKind.Design,
            new Dictionary<string, string> { ["mode"] = "strict" });
        var source = Assert.Single(await ((IActivityDefinitionDraftStore)harness.Stores).ListByDefinitionAsync(seeded.DefinitionId));
        var recoveredContract = new ActivityContract(
            "recovered",
            [new("note", "Note", new("String", Elsa.Primitives.Models.CollectionKind.Single), true, true, null, "elsa.json")],
            [new("result", "Result", new("String", Elsa.Primitives.Models.CollectionKind.Single), true, false, "elsa.json")],
            [new("done", "Done", true)]);

        var copy = await harness.Service.CreateConflictCopyAsync(new(
            source.Id,
            1,
            recoveredContract.ToView(),
            Harness.Manifest("{\"local\":true}"),
            [new("root", Harness.Json("{\"x\":42}"))],
            "Recovered local work"), default);

        Assert.NotEqual(source.Id, copy.DraftId);
        Assert.Equal(source.DefinitionId, copy.DefinitionId);
        Assert.Equal(source.SourceVersionId, copy.SourceVersionId);
        Assert.Equal(1, copy.Revision);
        Assert.Equal("Recovered local work", copy.PresentationLabel);
        Assert.Equal("recovered", copy.Contract.ContractSchemaVersion);
        Assert.True(Assert.Single(copy.Contract.Inputs).IsNullable);
        Assert.True(Assert.Single(copy.Contract.Outputs).IsNullable); // String TYPE accepts null.
        Assert.Equal(42, copy.Layout.Single().Data.GetProperty("x").GetInt32());
        var persistedCopy = await ((IActivityDefinitionDraftStore)harness.Stores).FindAsync(copy.DraftId);
        Assert.Equal("strict", persistedCopy!.State.Options["mode"]);
        Assert.Equal(1, (await ((IActivityDefinitionDraftStore)harness.Stores).FindAsync(source.Id))!.Revision);

        await harness.Service.UpdateDraftPresentationAsync(new(source.Id, 1, "Server changed"), default);
        var before = (await ((IActivityDefinitionDraftStore)harness.Stores).ListByDefinitionAsync(source.DefinitionId)).Count;
        var stale = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Service.CreateConflictCopyAsync(new(
            source.Id,
            1,
            Harness.Contract("stale").ToView(),
            Harness.Manifest("{}"),
            [],
            "Must not persist"), default));

        Assert.Equal("activity.draft.stale-revision", stale.ErrorCode);
        Assert.Equal(before, (await ((IActivityDefinitionDraftStore)harness.Stores).ListByDefinitionAsync(source.DefinitionId)).Count);
    }

    [Fact]
    public async Task Replace_rejects_contract_types_outside_capability_catalog_without_revision_change()
    {
        var harness = new Harness();
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);
        var draftId = created.Draft.DraftId;
        var contract = new ActivityContract(
            "1",
            [],
            [new("result", "Result", new("acme.unknown", Elsa.Primitives.Models.CollectionKind.List), false, false, "unknown.driver")],
            []);

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Service.ReplaceDraftAsync(
            new(draftId, 1, contract.ToView(), Harness.Manifest("{}"), []), default));

        Assert.Equal("activity.contract.capability-rejected", exception.ErrorCode);
        Assert.Contains(exception.Diagnostics, x => x.Code == "activity.contract.type-unavailable");
        Assert.Equal(1, (await ((IActivityDefinitionDraftStore)harness.Stores).FindAsync(draftId))!.Revision);
    }

    [Fact]
    public async Task Full_state_replace_preserves_provider_neutral_draft_options()
    {
        var harness = new Harness();
        var seeded = await harness.SeedDefinitionAsync(
            ActivityContentAuthorityKind.Design,
            new Dictionary<string, string> { ["mode"] = "strict" });
        var draft = Assert.Single(await ((IActivityDefinitionDraftStore)harness.Stores).ListByDefinitionAsync(seeded.DefinitionId));

        await harness.Service.ReplaceDraftAsync(new(draft.Id, 1, Harness.Contract().ToView(), Harness.Manifest("{}"), []), default);

        var persisted = await ((IActivityDefinitionDraftStore)harness.Stores).FindAsync(draft.Id);
        Assert.Equal("strict", persisted!.State.Options["mode"]);
    }

    [Fact]
    public async Task Contract_proposal_is_exact_read_only_and_provider_neutral()
    {
        var provider = new ProposalProvider(_ => new(
            [new("outcome:approved", ActivityContractProposalOperation.Add, ActivityContractMemberKind.Outcome, "approved", Outcome: new("approved", "Approved", true))],
            []));
        var harness = new Harness(provider: provider);
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);
        var draft = await harness.Service.GetDraftViewAsync(created.Draft.DraftId, default);

        var proposal = await harness.Proposals.ProposeAsync(new(
            draft.DraftId,
            draft.Revision,
            draft.Provider.ProviderKey,
            draft.Provider.SchemaVersion,
            draft.Provider.ManifestFingerprint), default);

        var change = Assert.Single(proposal.Changes);
        Assert.Equal("outcome:approved", change.ChangeId);
        Assert.Equal("Approved", change.Outcome!.Name);
        Assert.StartsWith("sha256:", proposal.ProposalFingerprint, StringComparison.Ordinal);
        Assert.Equal(1, provider.ProposalCalls);
        Assert.Equal(1, (await ((IActivityDefinitionDraftStore)harness.Stores).FindAsync(draft.DraftId))!.Revision);
    }

    [Fact]
    public async Task Applying_exact_selected_proposal_changes_only_contract_and_revision()
    {
        var provider = new ProposalProvider(_ => new(
            [new("outcome:approved", ActivityContractProposalOperation.Add, ActivityContractMemberKind.Outcome, "approved", Outcome: new("approved", "Approved", true))],
            []));
        var harness = new Harness(provider: provider);
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);
        var before = await harness.Service.GetDraftViewAsync(created.Draft.DraftId, default);
        var proposal = await harness.Proposals.ProposeAsync(new(
            before.DraftId,
            before.Revision,
            before.Provider.ProviderKey,
            before.Provider.SchemaVersion,
            before.Provider.ManifestFingerprint), default);

        var applied = await harness.Proposals.ApplyAsync(new(
            before.DraftId,
            before.Revision,
            before.Provider.ProviderKey,
            before.Provider.SchemaVersion,
            before.Provider.ManifestFingerprint,
            proposal.ProposalFingerprint,
            ["outcome:approved"]), default);

        Assert.Equal(2, applied.Revision);
        Assert.Contains(applied.Contract.Outcomes, x => x.ReferenceKey == "approved");
        Assert.Equal(before.Layout, applied.Layout);
        Assert.Equal(before.Provider, applied.Provider);
    }

    [Fact]
    public async Task Provider_proposal_preserves_explicit_member_nullability_through_apply()
    {
        var proposedInput = new ActivityInputContract(
            "note",
            "Note",
            new("String", Elsa.Primitives.Models.CollectionKind.Single),
            true,
            true,
            null,
            "elsa.json");
        var provider = new ProposalProvider(_ => new(
            [new("input:add:note", ActivityContractProposalOperation.Add, ActivityContractMemberKind.Input, "note", Input: proposedInput)],
            []));
        var harness = new Harness(provider: provider, capabilityCatalog: new NullableStringCapabilityCatalog());
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);
        var before = await harness.Service.GetDraftViewAsync(created.Draft.DraftId, default);

        var proposal = await harness.Proposals.ProposeAsync(new(
            before.DraftId,
            before.Revision,
            before.Provider.ProviderKey,
            before.Provider.SchemaVersion,
            before.Provider.ManifestFingerprint), default);
        Assert.True(Assert.Single(proposal.Changes).Input!.IsNullable);

        var applied = await harness.Proposals.ApplyAsync(new(
            before.DraftId,
            before.Revision,
            before.Provider.ProviderKey,
            before.Provider.SchemaVersion,
            before.Provider.ManifestFingerprint,
            proposal.ProposalFingerprint,
            ["input:add:note"]), default);

        var input = Assert.Single(applied.Contract.Inputs);
        Assert.True(input.IsRequired);
        Assert.True(input.IsNullable);
    }

    [Fact]
    public async Task Stale_proposal_binding_fails_before_provider_invocation()
    {
        var provider = new ProposalProvider(_ => new([], []));
        var harness = new Harness(provider: provider);
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);
        var draft = await harness.Service.GetDraftViewAsync(created.Draft.DraftId, default);

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Proposals.ProposeAsync(new(
            draft.DraftId,
            draft.Revision + 1,
            draft.Provider.ProviderKey,
            draft.Provider.SchemaVersion,
            draft.Provider.ManifestFingerprint), default));

        Assert.Equal("activity.contract.proposal-stale", exception.ErrorCode);
        Assert.Equal(0, provider.ProposalCalls);
    }

    [Fact]
    public async Task Contract_proposal_requires_provider_authorization_before_invocation()
    {
        var stores = new InMemoryReusableActivityStores();
        var provider = new ProposalProvider(_ => new([], []));
        var owner = new Harness(stores: stores, provider: provider);
        var created = await owner.Service.CreateDefinitionAsync(owner.CreateDefinitionCommand(), default);
        var draft = await owner.Service.GetDraftViewAsync(created.Draft.DraftId, default);
        var caller = new Harness(stores: stores, provider: provider, canAuthorProvider: false);

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() => caller.Proposals.ProposeAsync(new(
            draft.DraftId,
            draft.Revision,
            draft.Provider.ProviderKey,
            draft.Provider.SchemaVersion,
            draft.Provider.ManifestFingerprint), default));

        Assert.Equal(403, exception.StatusCode);
        Assert.Equal("activity.authorization.denied", exception.ErrorCode);
        Assert.Equal(0, provider.ProposalCalls);
    }

    [Fact]
    public async Task Contract_proposal_rejects_an_unavailable_exact_provider_schema()
    {
        var harness = new Harness();
        var seeded = await harness.SeedDefinitionAsync(
            ActivityContentAuthorityKind.Design,
            manifest: new("elsa.activity-graph", "missing", Harness.Json("{}")));
        var draft = Assert.Single(await ((IActivityDefinitionDraftStore)harness.Stores).ListByDefinitionAsync(seeded.DefinitionId));

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Proposals.ProposeAsync(new(
            draft.Id,
            draft.Revision,
            draft.State.Provider.ProviderKey,
            draft.State.Provider.SchemaVersion,
            ActivityProviderManifestFingerprint.Compute(draft.State.Provider)), default));

        Assert.Equal(422, exception.StatusCode);
        Assert.Equal("activity.provider.schema-unavailable", exception.ErrorCode);
    }

    [Fact]
    public async Task Stale_proposal_fingerprint_fails_closed_without_write()
    {
        var provider = new ProposalProvider(_ => new(
            [new("outcome:approved", ActivityContractProposalOperation.Add, ActivityContractMemberKind.Outcome, "approved", Outcome: new("approved", "Approved", true))],
            []));
        var harness = new Harness(provider: provider);
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);
        var draft = await harness.Service.GetDraftViewAsync(created.Draft.DraftId, default);

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Proposals.ApplyAsync(new(
            draft.DraftId,
            draft.Revision,
            draft.Provider.ProviderKey,
            draft.Provider.SchemaVersion,
            draft.Provider.ManifestFingerprint,
            "sha256:stale",
            ["outcome:approved"]), default));

        Assert.Equal("activity.contract.proposal-stale", exception.ErrorCode);
        Assert.Equal(1, (await ((IActivityDefinitionDraftStore)harness.Stores).FindAsync(draft.DraftId))!.Revision);
    }

    [Fact]
    public async Task Changed_review_diagnostics_make_an_otherwise_identical_proposal_stale()
    {
        var phase = 0;
        var provider = new ProposalProvider(_ => new(
            [new("outcome:approved", ActivityContractProposalOperation.Add, ActivityContractMemberKind.Outcome, "approved", Outcome: new("approved", "Approved", true))],
            [new($"activity.test.warning.{++phase}", ActivityDiagnosticSeverity.Warning, "Review warning.", new("ActivityDraft", "draft"))]));
        var harness = new Harness(provider: provider);
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);
        var draft = await harness.Service.GetDraftViewAsync(created.Draft.DraftId, default);
        var proposal = await harness.Proposals.ProposeAsync(new(
            draft.DraftId,
            draft.Revision,
            draft.Provider.ProviderKey,
            draft.Provider.SchemaVersion,
            draft.Provider.ManifestFingerprint), default);

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Proposals.ApplyAsync(new(
            draft.DraftId,
            draft.Revision,
            draft.Provider.ProviderKey,
            draft.Provider.SchemaVersion,
            draft.Provider.ManifestFingerprint,
            proposal.ProposalFingerprint,
            ["outcome:approved"]), default));

        Assert.Equal("activity.contract.proposal-stale", exception.ErrorCode);
        Assert.Equal(1, (await ((IActivityDefinitionDraftStore)harness.Stores).FindAsync(draft.DraftId))!.Revision);
    }

    [Fact]
    public async Task Malformed_provider_proposal_is_safely_rejected()
    {
        var provider = new ProposalProvider(_ => new(
            [new("bad", ActivityContractProposalOperation.Add, ActivityContractMemberKind.Outcome, "approved", Input: new("input", "Input", new("System.String", Elsa.Primitives.Models.CollectionKind.Single), false, false, null, "elsa.json"))],
            []));
        var harness = new Harness(provider: provider);
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);
        var draft = await harness.Service.GetDraftViewAsync(created.Draft.DraftId, default);

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Proposals.ProposeAsync(new(
            draft.DraftId,
            draft.Revision,
            draft.Provider.ProviderKey,
            draft.Provider.SchemaVersion,
            draft.Provider.ManifestFingerprint), default));

        Assert.Equal(502, exception.StatusCode);
        Assert.Equal("activity.provider.proposal-invalid", exception.ErrorCode);
    }

    [Fact]
    public async Task Source_owned_definition_rejects_draft_mutation_with_content_authority_code()
    {
        var harness = new Harness();
        var source = await harness.SeedDefinitionAsync(ActivityContentAuthorityKind.ProviderSource);

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Service.CreateDraftAsync(
            new(source.DefinitionId, null, Harness.Manifest("{}"), Harness.Contract().ToView(), []),
            default));

        Assert.Equal(409, exception.StatusCode);
        Assert.Equal("activity.definition.content-authority", exception.ErrorCode);
        Assert.Single(await ((IActivityDefinitionDraftStore)harness.Stores).ListByDefinitionAsync(source.DefinitionId));
    }

    [Fact]
    public async Task Clone_uses_exact_version_contract_manifest_and_layout_without_mutating_source()
    {
        var harness = new Harness();
        var source = await harness.SeedDefinitionAsync(ActivityContentAuthorityKind.Design);
        harness.SeedVersion(source.DefinitionId, "version-1", Harness.Manifest("{\"source\":true}"), Harness.Contract("source"));

        var clone = await harness.Service.CreateDraftAsync(new(source.DefinitionId, "version-1"), default);

        Assert.Equal("version-1", clone.SourceVersionId);
        Assert.Equal("source", clone.Contract.ContractSchemaVersion);
        Assert.True(clone.Provider.Payload!.Value.GetProperty("source").GetBoolean());
        Assert.Equal("source-node", Assert.Single(clone.Layout).NodeId);
        var publication = await ((IActivityDefinitionVersionPublicationStore)harness.Stores).FindAsync("version-1");
        Assert.True(publication!.Provider.Payload.GetProperty("source").GetBoolean());
    }

    [Fact]
    public async Task Clone_rejects_an_explicit_empty_layout_as_extra_request_state()
    {
        var harness = new Harness();
        var source = await harness.SeedDefinitionAsync(ActivityContentAuthorityKind.Design);
        harness.SeedVersion(source.DefinitionId, "version-1", Harness.Manifest("{\"source\":true}"), Harness.Contract("source"));

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Service.CreateDraftAsync(
            new(source.DefinitionId, "version-1", Layout: []),
            default));

        Assert.Equal(400, exception.StatusCode);
        Assert.Equal("activity.request.invalid", exception.ErrorCode);
        Assert.Single(await ((IActivityDefinitionDraftStore)harness.Stores).ListByDefinitionAsync(source.DefinitionId));
    }

    [Fact]
    public async Task Source_owned_fork_is_previewed_then_applied_with_exact_reserved_identity_and_replay_receipt()
    {
        var harness = new Harness();
        var source = await harness.SeedDefinitionAsync(ActivityContentAuthorityKind.ProviderSource);
        harness.SeedVersion(source.DefinitionId, "source-version", Harness.Manifest("{\"source\":true}"), Harness.Contract("source"));

        var preview = await harness.Forks.PreviewAsync(new(
            source.DefinitionId,
            "preview-operation-1",
            "source-version",
            " Custom ",
            " Forked ",
            null,
            "target.provider",
            "1"), default);
        Assert.Equal(ActivityForkCandidateLifecycleView.Reserved, preview.Status);
        Assert.Equal("Custom", preview.Presentation.Category);
        Assert.Equal("Forked", preview.Presentation.DisplayName);
        Assert.Equal(ActivityDefinitionVersionLifecycle.Active, preview.Source.Lifecycle);
        Assert.Equal("source", preview.Target.Contract.ContractSchemaVersion);
        Assert.Equal(preview.ContractComparison.SourceFingerprint, preview.ContractComparison.TargetFingerprint);
        Assert.NotEqual(source.DefinitionId, preview.Target.DefinitionId);
        Assert.DoesNotContain(harness.Stores.Definitions, x => x.Id == preview.Target.DefinitionId);

        var applied = await harness.Forks.ApplyAsync(
            new(preview.CandidateId, preview.RequestFingerprint, "fork-operation-1"),
            default);
        var replay = await harness.Forks.ApplyAsync(
            new(preview.CandidateId, preview.RequestFingerprint, "fork-operation-1"),
            default);
        var status = await harness.Forks.GetStatusAsync(new("fork-operation-1"), default);

        Assert.Equal(ActivityForkOutcomeView.Applied, applied.Outcome);
        Assert.Equal(ActivityForkOutcomeView.AlreadyApplied, replay.Outcome);
        Assert.Equal(ActivityForkOutcomeView.Applied, status.Outcome);
        Assert.Equal(preview.Target.DefinitionId, applied.Definition.DefinitionId);
        Assert.Equal(preview.Target.ActivityTypeKey, applied.Definition.ActivityTypeKey);
        Assert.Equal(preview.Target.DraftId, applied.Draft.DraftId);
        Assert.Equal(applied.Definition.DefinitionId, replay.Definition.DefinitionId);
        Assert.Equal(ActivityContentAuthorityKind.Design, applied.Definition.ContentAuthority.Kind);
        Assert.Equal(WellKnownActivityContentAuthorities.Design, applied.Definition.ContentAuthority.AuthorityKey);
        Assert.Equal(new(source.DefinitionId, "source-version", "1.0.0"), applied.Definition.ForkedFrom);
        Assert.Equal("source-version", applied.Draft.SourceVersionId);
        Assert.Equal(ActivityContentAuthorityKind.ProviderSource, (await harness.Stores.FindAsync(source.DefinitionId))!.ContentAuthority.Kind);
    }

    [Fact]
    public async Task Fork_apply_rejects_a_source_lifecycle_change_after_preview_without_creating_the_target()
    {
        var harness = new Harness();
        var preview = await harness.PreviewForkAsync();
        harness.Stores.SetPublicationLifecycle(
            preview.Source.VersionId,
            ActivityDefinitionVersionLifecycle.Revoked);

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() =>
            harness.Forks.ApplyAsync(
                new(preview.CandidateId, preview.RequestFingerprint, "lifecycle-changed-operation"),
                default));

        Assert.Equal("activity.fork.candidate-stale", exception.ErrorCode);
        Assert.DoesNotContain(harness.Stores.Definitions, x => x.Id == preview.Target.DefinitionId);
    }

    [Fact]
    public async Task Fork_preview_concurrent_and_normalized_retries_converge_on_the_first_reserved_identities()
    {
        var harness = new Harness();
        var source = await harness.SeedDefinitionAsync(ActivityContentAuthorityKind.ProviderSource);
        harness.SeedVersion(source.DefinitionId, "source-version", Harness.Manifest("{\"source\":true}"), Harness.Contract("source"));
        var command = new PreviewReusableActivityFork(
            source.DefinitionId,
            "preview-operation",
            "source-version",
            " Custom ",
            " Forked ",
            null,
            "target.provider",
            "1");

        var previews = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => harness.Forks.PreviewAsync(command, default)));
        var normalizedRetry = await harness.Forks.PreviewAsync(
            command with { Category = "Custom", DisplayName = "Forked" },
            default);

        Assert.Single(previews.Select(x => x.CandidateId).Append(normalizedRetry.CandidateId).Distinct(StringComparer.Ordinal));
        Assert.Single(previews.Select(x => x.Target.DefinitionId).Append(normalizedRetry.Target.DefinitionId).Distinct(StringComparer.Ordinal));
        Assert.Single(previews.Select(x => x.Target.DraftId).Append(normalizedRetry.Target.DraftId).Distinct(StringComparer.Ordinal));
        Assert.DoesNotContain(harness.Stores.Definitions, x => x.Id == normalizedRetry.Target.DefinitionId);
    }

    [Fact]
    public async Task Fork_preview_key_rejects_changed_material_and_expiry_without_allocating_replacement()
    {
        var harness = new Harness();
        var source = await harness.SeedDefinitionAsync(ActivityContentAuthorityKind.ProviderSource);
        harness.SeedVersion(source.DefinitionId, "source-version", Harness.Manifest("{\"source\":true}"), Harness.Contract("source"));
        var command = new PreviewReusableActivityFork(
            source.DefinitionId,
            "preview-operation",
            "source-version",
            "Custom",
            "Forked",
            null,
            "target.provider",
            "1");
        var preview = await harness.Forks.PreviewAsync(command, default);

        var changed = await Assert.ThrowsAsync<ActivityAuthoringException>(() =>
            harness.Forks.PreviewAsync(command with { DisplayName = "Changed" }, default));
        harness.Advance(TimeSpan.FromMinutes(16));
        var expired = await Assert.ThrowsAsync<ActivityAuthoringException>(() =>
            harness.Forks.PreviewAsync(command, default));

        Assert.Equal("activity.fork.preview-idempotency-conflict", changed.ErrorCode);
        Assert.Equal("activity.fork.preview-expired", expired.ErrorCode);
        Assert.DoesNotContain(harness.Stores.Definitions, x => x.Id == preview.Target.DefinitionId);
    }

    [Fact]
    public async Task Fork_preview_retry_recovers_the_first_reservation_after_a_lost_success_response()
    {
        var stores = new InMemoryReusableActivityStores();
        var failing = new Harness(
            stores: stores,
            decorateSaveCommand: inner => new CommitThenThrowForkCandidateCommand(inner));
        var source = await failing.SeedDefinitionAsync(ActivityContentAuthorityKind.ProviderSource);
        failing.SeedVersion(source.DefinitionId, "source-version", Harness.Manifest("{\"source\":true}"), Harness.Contract("source"));
        var command = new PreviewReusableActivityFork(
            source.DefinitionId,
            "preview-operation",
            "source-version",
            "Custom",
            "Forked",
            null,
            "target.provider",
            "1");
        var unknown = await Assert.ThrowsAsync<ActivityAuthoringException>(() =>
            failing.Forks.PreviewAsync(command, default));
        var retry = new Harness(stores: stores);

        var recovered = await retry.Forks.PreviewAsync(command, default);

        Assert.Equal("activity.fork.outcome-unknown", unknown.ErrorCode);
        Assert.Equal("Forked", recovered.Presentation.DisplayName);
        Assert.DoesNotContain(stores.Definitions, x => x.Id == recovered.Target.DefinitionId);
    }

    [Fact]
    public async Task Fork_apply_rejects_tampered_and_expired_candidates_without_creating_the_reserved_target()
    {
        var harness = new Harness();
        var preview = await harness.PreviewForkAsync();

        var tampered = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Forks.ApplyAsync(
            new($"{preview.CandidateId}x", preview.RequestFingerprint, "tampered-operation"),
            default));
        harness.Advance(TimeSpan.FromMinutes(16));
        var expired = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Forks.ApplyAsync(
            new(preview.CandidateId, preview.RequestFingerprint, "expired-operation"),
            default));

        Assert.Equal("activity.fork.candidate-stale", tampered.ErrorCode);
        Assert.Equal(410, expired.StatusCode);
        Assert.Equal("activity.fork.candidate-expired", expired.ErrorCode);
        Assert.DoesNotContain(harness.Stores.Definitions, x => x.Id == preview.Target.DefinitionId);
    }

    [Fact]
    public async Task Fork_candidate_is_bound_to_the_reviewing_actor_and_access_profile()
    {
        var stores = new InMemoryReusableActivityStores();
        var owner = new Harness(stores: stores);
        var preview = await owner.PreviewForkAsync();
        var otherActor = new Harness(stores: stores, actorId: "actor-b");

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() => otherActor.Forks.ApplyAsync(
            new(preview.CandidateId, preview.RequestFingerprint, "foreign-operation"),
            default));

        Assert.Equal(403, exception.StatusCode);
        Assert.Equal("activity.authorization.denied", exception.ErrorCode);
        Assert.DoesNotContain(stores.Definitions, x => x.Id == preview.Target.DefinitionId);
    }

    [Fact]
    public async Task Fork_apply_collision_and_idempotency_conflict_are_typed_and_leave_no_partial_target()
    {
        var collisionHarness = new Harness();
        var collisionPreview = await collisionHarness.PreviewForkAsync();
        await collisionHarness.SeedReservedDefinitionCollisionAsync(collisionPreview);

        var collision = await Assert.ThrowsAsync<ActivityAuthoringException>(() => collisionHarness.Forks.ApplyAsync(
            new(collisionPreview.CandidateId, collisionPreview.RequestFingerprint, "collision-operation"),
            default));

        Assert.Equal("activity.fork.collision", collision.ErrorCode);
        Assert.DoesNotContain(collisionHarness.Stores.Definitions, x =>
            x.Id == collisionPreview.Target.DefinitionId && x.ActivityTypeKey == collisionPreview.Target.ActivityTypeKey);

        var idempotencyHarness = new Harness();
        var first = await idempotencyHarness.PreviewForkAsync();
        var second = await idempotencyHarness.PreviewForkAsync();
        await idempotencyHarness.Forks.ApplyAsync(new(first.CandidateId, first.RequestFingerprint, "shared-operation"), default);

        var idempotency = await Assert.ThrowsAsync<ActivityAuthoringException>(() => idempotencyHarness.Forks.ApplyAsync(
            new(second.CandidateId, second.RequestFingerprint, "shared-operation"),
            default));

        Assert.Equal("activity.fork.idempotency-conflict", idempotency.ErrorCode);
        Assert.DoesNotContain(idempotencyHarness.Stores.Definitions, x => x.Id == second.Target.DefinitionId);
    }

    [Fact]
    public async Task Fork_apply_reconciles_a_lost_success_response_from_the_durable_receipt()
    {
        var harness = new Harness(decorateApplyCommand: inner => new CommitThenThrowForkCommand(inner));
        var preview = await harness.PreviewForkAsync();

        var receipt = await harness.Forks.ApplyAsync(
            new(preview.CandidateId, preview.RequestFingerprint, "lost-response-operation"),
            default);

        Assert.Equal(ActivityForkOutcomeView.AlreadyApplied, receipt.Outcome);
        Assert.Contains(harness.Stores.Definitions, x => x.Id == preview.Target.DefinitionId);
    }

    [Fact]
    public async Task Fork_apply_exact_replay_remains_idempotent_after_candidate_retention_cleanup()
    {
        var harness = new Harness();
        var preview = await harness.PreviewForkAsync();
        var command = new ApplyReusableActivityFork(
            preview.CandidateId,
            preview.RequestFingerprint,
            "retained-receipt-operation");
        await harness.Forks.ApplyAsync(command, default);
        harness.Advance(TimeSpan.FromDays(2));
        await harness.PruneForkCandidatesAsync();

        var replay = await harness.Forks.ApplyAsync(command, default);
        var status = await harness.Forks.GetStatusAsync(new(command.IdempotencyKey), default);

        Assert.Equal(ActivityForkOutcomeView.AlreadyApplied, replay.Outcome);
        Assert.Equal(ActivityForkOutcomeView.Applied, status.Outcome);
        Assert.Equal(preview.Target.DefinitionId, replay.Definition.DefinitionId);
    }

    [Fact]
    public async Task Fork_apply_reports_unknown_outcome_when_failure_has_no_durable_receipt()
    {
        var harness = new Harness(decorateApplyCommand: _ => new ThrowBeforeCommitForkCommand());
        var preview = await harness.PreviewForkAsync();

        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Forks.ApplyAsync(
            new(preview.CandidateId, preview.RequestFingerprint, "failed-operation"),
            default));

        Assert.Equal(500, exception.StatusCode);
        Assert.Equal("activity.fork.outcome-unknown", exception.ErrorCode);
        Assert.DoesNotContain(harness.Stores.Definitions, x => x.Id == preview.Target.DefinitionId);
    }

    /// <summary>
    /// A schema write refusal saved nothing, so its outcome is known: it leaves as itself, for the API to answer 409,
    /// and is never the 500 of an apply whose outcome is unknown.
    /// </summary>
    [Fact]
    public async Task Fork_apply_lets_a_schema_write_refusal_leave_as_itself()
    {
        var harness = new Harness(decorateApplyCommand: _ => new RefusingForkCommand());
        var preview = await harness.PreviewForkAsync();

        await Assert.ThrowsAsync<ForkWriteRefusal>(() => harness.Forks.ApplyAsync(
            new(preview.CandidateId, preview.RequestFingerprint, "refused-operation"),
            default));

        Assert.DoesNotContain(harness.Stores.Definitions, x => x.Id == preview.Target.DefinitionId);
    }

    [Fact]
    public async Task Provider_migration_creates_a_new_draft_and_preserves_source_revision_and_original()
    {
        var harness = new Harness();
        var source = await harness.SeedDefinitionAsync(ActivityContentAuthorityKind.Design);
        harness.SeedVersion(source.DefinitionId, "source-version", Harness.Manifest("{\"source\":true}"), Harness.Contract("source"), [new("source-node", "Published step", "Published context")]);
        var clone = await harness.Service.CreateDraftAsync(new(source.DefinitionId, "source-version"), default);

        var migrated = await harness.Service.MigrateDraftAsync(new(
            clone.DraftId,
            clone.Revision,
            "target.provider",
            "1"), default);

        Assert.Equal(clone.ActivityPresentation, migrated.ActivityPresentation);
        Assert.Equal("Published step", Assert.Single(migrated.ActivityPresentation).DisplayName);
        Assert.Equal("Published context", Assert.Single((await harness.Service.GetVersionAsync("source-version", default)).ActivityPresentation).Description);
        Assert.NotEqual(clone.DraftId, migrated.DraftId);
        Assert.Equal("source-version", migrated.SourceVersionId);
        Assert.Equal("target.provider", migrated.Provider.ProviderKey);
        Assert.Equal(clone.Contract.ContractSchemaVersion, migrated.Contract.ContractSchemaVersion);
        Assert.Equal(clone.Contract.Outcomes.Select(x => x.ReferenceKey), migrated.Contract.Outcomes.Select(x => x.ReferenceKey));
        Assert.Equal(ActivityDefinitionDraftStatus.Active, (await ((IActivityDefinitionDraftStore)harness.Stores).FindAsync(clone.DraftId))!.Status);
        Assert.Equal("elsa.activity-graph", (await ((IActivityDefinitionDraftStore)harness.Stores).FindAsync(clone.DraftId))!.State.Provider.ProviderKey);
    }

    [Fact]
    public async Task Undeclared_migrations_are_rejected_before_a_permissive_provider_runs()
    {
        var targetProvider = new MigratingProvider("target.provider", []);
        var harness = new Harness(targetProvider: targetProvider);
        var design = await harness.SeedDefinitionAsync(ActivityContentAuthorityKind.Design);
        harness.SeedVersion(design.DefinitionId, "design-version", Harness.Manifest("{}"), Harness.Contract());
        var draft = await harness.Service.CreateDraftAsync(new(design.DefinitionId, "design-version"), default);
        var source = await harness.SeedDefinitionAsync(ActivityContentAuthorityKind.ProviderSource);
        harness.SeedVersion(source.DefinitionId, "source-version", Harness.Manifest("{}"), Harness.Contract());

        var draftMigration = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Service.MigrateDraftAsync(
            new(draft.DraftId, draft.Revision, "target.provider", "1"), default));
        var forkPreview = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Forks.PreviewAsync(
            new(source.DefinitionId, "undeclared-fork", "source-version", "Custom", "Forked", null, "target.provider", "1"), default));

        Assert.Equal("activity.provider.migration-unsupported", draftMigration.ErrorCode);
        Assert.Equal("activity.provider.migration-unsupported", forkPreview.ErrorCode);
        Assert.Equal(0, targetProvider.MigrationCalls);
    }

    [Fact]
    public async Task Explicit_cross_provider_migration_works_and_apply_rechecks_the_declaration()
    {
        var targetProvider = new MigratingProvider("target.provider", [new("elsa.activity-graph", "1")]);
        var harness = new Harness(targetProvider: targetProvider);
        var design = await harness.SeedDefinitionAsync(ActivityContentAuthorityKind.Design);
        harness.SeedVersion(design.DefinitionId, "design-version", Harness.Manifest("{}"), Harness.Contract());
        var draft = await harness.Service.CreateDraftAsync(new(design.DefinitionId, "design-version"), default);
        var migrated = await harness.Service.MigrateDraftAsync(new(draft.DraftId, draft.Revision, "target.provider", "1"), default);
        var source = await harness.SeedDefinitionAsync(ActivityContentAuthorityKind.ProviderSource);
        harness.SeedVersion(source.DefinitionId, "source-version", Harness.Manifest("{}"), Harness.Contract());
        var preview = await harness.Forks.PreviewAsync(
            new(source.DefinitionId, "declared-fork", "source-version", "Custom", "Forked", null, "target.provider", "1"), default);
        var callsAfterPreview = targetProvider.MigrationCalls;
        targetProvider.MigratableFrom.Clear();

        var apply = await Assert.ThrowsAsync<ActivityAuthoringException>(() => harness.Forks.ApplyAsync(
            new(preview.CandidateId, preview.RequestFingerprint, "declaration-removed"), default));

        Assert.Equal("target.provider", migrated.Provider.ProviderKey);
        Assert.Equal("target.provider", preview.Target.ProviderKey);
        Assert.Equal(2, callsAfterPreview);
        Assert.Equal(callsAfterPreview, targetProvider.MigrationCalls);
        Assert.Equal("activity.provider.migration-unsupported", apply.ErrorCode);
        Assert.DoesNotContain(harness.Stores.Definitions, definition => definition.Id == preview.Target.DefinitionId);
    }

    [Fact]
    public async Task Validation_findings_are_the_result_and_are_stored_for_the_exact_revision()
    {
        var harness = new Harness(invalidValidation: true);
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);
        var draftId = created.Draft.DraftId;

        var result = await harness.Service.ValidateDraftAsync(new(draftId, 1), default);

        Assert.False(result.IsValid);
        Assert.Equal("activity.test.invalid", Assert.Single(result.Diagnostics).Code);
        var persisted = await ((IActivityDraftValidationStore)harness.Stores).FindAsync(draftId, 1);
        Assert.NotNull(persisted);
        Assert.False(persisted!.IsValid);
    }

    [Fact]
    public async Task Validation_can_be_repeated_for_the_same_exact_revision()
    {
        var harness = new Harness(invalidValidation: true);
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);
        var draftId = created.Draft.DraftId;

        await harness.Service.ValidateDraftAsync(new(draftId, 1), default);
        var first = await ((IActivityDraftValidationStore)harness.Stores).FindAsync(draftId, 1);
        var repeated = await harness.Service.ValidateDraftAsync(new(draftId, 1), default);
        var stored = await ((IActivityDraftValidationStore)harness.Stores).FindAsync(draftId, 1);

        Assert.NotNull(first);
        Assert.Equal(first!.Id, stored!.Id);
        Assert.Equal(1, repeated.Revision);
        Assert.Equal("activity.test.invalid", Assert.Single(repeated.Diagnostics).Code);
    }

    [Theory]
    [InlineData("create definition")]
    [InlineData("create draft")]
    [InlineData("replace")]
    [InlineData("conflict copy")]
    [InlineData("migrate")]
    [InlineData("fork")]
    public async Task A_credential_in_an_activity_of_an_unfinished_draft_is_refused_and_nothing_is_stored(string operation)
    {
        var harness = new Harness(candidateProjector: new RejectedCandidateProjector(hiddenVersion: true));
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);
        var (definitionId, draftId) = (created.Definition.DefinitionId, created.Draft.DraftId);
        harness.Credentials.Refuses = true;

        Func<Task> write = operation switch
        {
            "create definition" => () => harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand() with { DisplayName = "Other" }, default),
            "create draft" => () => harness.Service.CreateDraftAsync(new(definitionId, null, Harness.Manifest("{}"), Harness.Contract("other").ToView(), []), default),
            "replace" => () => harness.Service.ReplaceDraftAsync(new(draftId, 1, Harness.Contract("other").ToView(), Harness.Manifest("{}"), []), default),
            "conflict copy" => () => harness.Service.CreateConflictCopyAsync(new(draftId, 1, Harness.Contract("other").ToView(), Harness.Manifest("{}"), []), default),
            "migrate" => () => harness.Service.MigrateDraftAsync(new(draftId, 1, "target.provider", "1"), default),
            _ => () => harness.PreviewForkAsync()
        };
        var refusal = await Assert.ThrowsAsync<ActivityAuthoringException>(write);

        Assert.Equal("activity.draft.refused", refusal.ErrorCode);
        Assert.Contains("input 'ApiKey' on activity 'node'", refusal.Message, StringComparison.Ordinal);
        Assert.Single(harness.Stores.Definitions, definition => definition.Id == definitionId);
        Assert.Equal(1, Assert.Single(await ((IActivityDefinitionDraftStore)harness.Stores).ListByDefinitionAsync(definitionId)).Revision);
    }

    [Fact]
    public async Task Discard_requires_the_exact_active_revision()
    {
        var harness = new Harness();
        var created = await harness.Service.CreateDefinitionAsync(harness.CreateDefinitionCommand(), default);
        var draftId = created.Draft.DraftId;

        await harness.Service.DiscardDraftAsync(new(draftId, 1), default);
        var discarded = await ((IActivityDefinitionDraftStore)harness.Stores).FindAsync(draftId);
        var exception = await Assert.ThrowsAsync<ActivityAuthoringException>(() =>
            harness.Service.DiscardDraftAsync(new(draftId, 1), default));

        Assert.Equal(ActivityDefinitionDraftStatus.Discarded, discarded!.Status);
        Assert.Equal(2, discarded.Revision);
        Assert.Equal("activity.draft.stale-revision", exception.ErrorCode);
    }

    private sealed class Harness
    {
        private readonly FixedIdentityGenerator _ids;
        private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 7, 15, 12, 0, 0, TimeSpan.Zero));
        private readonly TestAuthoringContext _context;

        public Harness(
            bool invalidValidation = false,
            string? tenantId = "tenant-a",
            InMemoryReusableActivityStores? stores = null,
            bool canReadProviderPayload = true,
            IActivityProvider? provider = null,
            bool canAuthorProvider = true,
            IActivityTypeKeyPolicy? typeKeyPolicy = null,
            IActivityContractCapabilityCatalog? capabilityCatalog = null,
            string actorId = "actor-a",
            string? authorizationProfile = null,
            Func<ISaveActivityForkCandidateCommand, ISaveActivityForkCandidateCommand>? decorateSaveCommand = null,
            Func<IApplyActivityForkCandidateCommand, IApplyActivityForkCandidateCommand>? decorateApplyCommand = null,
            IActivityProvider? targetProvider = null,
            CandidateCatalog? candidateCatalog = null,
            Action<ActivityDraftValidationRequest>? candidateValidation = null,
            IActivityDataSelectionDocumentProjector? candidateProjector = null)
        {
            _ids = new(tenantId ?? "global");
            _context = new(tenantId, canReadProviderPayload, canAuthorProvider, actorId, authorizationProfile);
            Stores = stores ?? new();
            var registry = new ActivityProviderRegistry([
                provider ?? new MigratingProvider("elsa.activity-graph"),
                targetProvider ?? new MigratingProvider("target.provider", [new("elsa.activity-graph", "1")])
            ]);
            var contractCapabilities = capabilityCatalog ?? new EmptyCapabilityCatalog();
            var credentials = new Elsa.Activities.Design.Api.Drafts.ActivityDraftCredentialAdmission([candidateProjector ?? new CandidateProjector()], Credentials);
            Service = new(
                Stores,
                Stores,
                Stores,
                Stores,
                Stores,
                Stores,
                Stores,
                Stores,
                Stores,
                Stores,
                Stores,
                Stores,
                Stores,
                Stores,
                registry,
                new StubValidator(_time, invalidValidation, candidateValidation),
                new ActivityContractAuthoringValidator(contractCapabilities),
                credentials,
                typeKeyPolicy ?? new DefaultActivityTypeKeyPolicy(),
                _ids,
                _time,
                _context,
                candidateCatalog is null ? [] : [candidateCatalog],
                [candidateProjector ?? new CandidateProjector()],
                new DefaultActivityStructureService([]));
            Proposals = new(Stores, Stores, registry, Stores, new ActivityContractAuthoringValidator(contractCapabilities), Service, _context);
            Forks = new(
                Stores,
                Stores,
                Stores,
                Stores,
                Stores,
                decorateSaveCommand?.Invoke(Stores) ?? Stores,
                Stores,
                decorateApplyCommand?.Invoke(Stores) ?? Stores,
                registry,
                new ActivityContractAuthoringValidator(contractCapabilities),
                credentials,
                typeKeyPolicy ?? new DefaultActivityTypeKeyPolicy(),
                _ids,
                new HmacActivityForkCandidateIdCodec(Options.Create(new ActivityTokenSigningOptions
                {
                    SigningKey = "0123456789abcdef0123456789abcdef"
                })),
                Options.Create(new ActivityForkReservationOptions()),
                _time,
                _context);
        }

        public InMemoryReusableActivityStores Stores { get; }
        public CredentialRule Credentials { get; } = new();
        public ReusableActivityAuthoringService Service { get; }
        public ActivityContractProposalService Proposals { get; }
        public ActivityForkService Forks { get; }

        public void RevokeManagement() => _context.AllowManage = false;

        public void Advance(TimeSpan duration) => _time.Advance(duration);

        public Task<int> PruneForkCandidatesAsync() =>
            Stores.ExecuteAsync(_time.GetUtcNow());

        public async Task<ActivityForkPreviewView> PreviewForkAsync()
        {
            var source = await SeedDefinitionAsync(ActivityContentAuthorityKind.ProviderSource);
            var versionId = $"source-version-{_ids.Generate()}";
            SeedVersion(source.DefinitionId, versionId, Manifest("{\"source\":true}"), Contract("source"));
            return await Forks.PreviewAsync(new(
                source.DefinitionId,
                $"preview-operation-{_ids.Generate()}",
                versionId,
                "Custom",
                "Forked",
                null,
                "target.provider",
                "1"), default);
        }

        public Task SeedReservedDefinitionCollisionAsync(ActivityForkPreviewView preview)
        {
            var now = _time.GetUtcNow();
            var collisionDefinition = new ActivityDefinition
            {
                Id = preview.Target.DefinitionId,
                TenantId = _context.TenantId,
                ActivityTypeKey = $"collision.{_ids.Generate()}",
                Category = "Collision",
                DisplayName = "Collision",
                CreatedAt = now,
                LastModifiedAt = now
            };
            var collisionAuthoring = new ActivityDefinitionAuthoringState
            {
                Id = $"collision-authoring-{_ids.Generate()}",
                TenantId = _context.TenantId,
                DefinitionId = collisionDefinition.Id,
                ContentAuthority = new(ActivityContentAuthorityKind.Design, WellKnownActivityContentAuthorities.Design),
                CreatedAt = now,
                LastModifiedAt = now
            };
            var collisionDraft = new ActivityDefinitionDraft
            {
                Id = $"collision-draft-{_ids.Generate()}",
                TenantId = _context.TenantId,
                DefinitionId = collisionDefinition.Id,
                Revision = 1,
                State = new(Contract(), Manifest("{}"), new Dictionary<string, string>()),
                CreatedAt = now,
                LastModifiedAt = now
            };
            var collisionLayout = new ActivityDefinitionDraftLayout
            {
                Id = $"collision-layout-{_ids.Generate()}",
                TenantId = _context.TenantId,
                DraftId = collisionDraft.Id,
                Revision = 1,
                CreatedAt = now,
                LastModifiedAt = now
            };
            return Stores.ExecuteAsync(new CreateActivityDefinitionRequest(
                collisionDefinition,
                collisionAuthoring,
                collisionDraft,
                collisionLayout));
        }

        public CreateReusableActivityDefinition CreateDefinitionCommand() => new(
            "Orders",
            "Calculate",
            null,
            Manifest("{\"secret\":42}"),
            Contract().ToView(),
            [new("root", Json("{\"x\":1}"))]);

        public async Task<ActivityDefinitionAuthoringState> SeedDefinitionAsync(
            ActivityContentAuthorityKind authority,
            IReadOnlyDictionary<string, string>? options = null,
            string? displayName = "Seed",
            ActivityContract? contract = null,
            ActivityProviderManifest? manifest = null)
        {
            var now = _time.GetUtcNow();
            var definitionId = $"seed-definition-{_ids.Generate()}";
            var draftId = $"seed-draft-{_ids.Generate()}";
            var definition = new ActivityDefinition
            {
                Id = definitionId,
                TenantId = _context.TenantId,
                ActivityTypeKey = $"seed.{definitionId}",
                Category = "Seed",
                DisplayName = displayName,
                CreatedAt = now,
                LastModifiedAt = now
            };
            var authoring = new ActivityDefinitionAuthoringState
            {
                Id = $"authoring-{_ids.Generate()}",
                TenantId = _context.TenantId,
                DefinitionId = definitionId,
                ContentAuthority = new(authority, authority == ActivityContentAuthorityKind.Design ? WellKnownActivityContentAuthorities.Design : "source.provider"),
                CreatedAt = now,
                LastModifiedAt = now
            };
            var draft = new ActivityDefinitionDraft
            {
                Id = draftId,
                TenantId = _context.TenantId,
                DefinitionId = definitionId,
                Revision = 1,
                State = new(contract ?? Contract(), manifest ?? Manifest("{}"), options ?? new Dictionary<string, string>()),
                CreatedAt = now,
                LastModifiedAt = now
            };
            var layout = new ActivityDefinitionDraftLayout
            {
                Id = $"layout-{_ids.Generate()}",
                TenantId = _context.TenantId,
                DraftId = draftId,
                Revision = 1,
                CreatedAt = now,
                LastModifiedAt = now
            };
            await Stores.ExecuteAsync(new CreateActivityDefinitionRequest(definition, authoring, draft, layout));
            return authoring;
        }

        public void SeedVersion(string definitionId, string versionId, ActivityProviderManifest manifest, ActivityContract contract, IReadOnlyList<ActivityNodePresentationRecord>? presentation = null)
        {
            var now = _time.GetUtcNow();
            Stores.SeedPublication(new()
            {
                Id = $"publication-{versionId}",
                TenantId = _context.TenantId,
                DefinitionVersionId = versionId,
                DefinitionId = definitionId,
                Version = "1.0.0",
                Contract = contract,
                Provider = manifest,
                TemplateId = $"template-{versionId}",
                TemplateHash = $"sha256-{versionId}",
                SourceReferenceId = $"source-reference-{versionId}",
                ProviderFingerprint = "provider/1",
                DirectDependencyCount = 0,
                ClosedTemplateCount = 1,
                RuntimeRequirements = [new("elsa.graph-activity", "1")],
                PublishedAt = now,
                CreatedAt = now,
                LastModifiedAt = now
            }, new()
            {
                Id = $"version-layout-{versionId}",
                TenantId = _context.TenantId,
                DefinitionVersionId = versionId,
                Records = [new("source-node", Json("{\"x\":7}"))],
                ActivityPresentation = presentation?.ToList() ?? [],
                CreatedAt = now,
                LastModifiedAt = now
            });
        }

        public static ActivityContract Contract(string schema = "1") => new(
            schema,
            [],
            [],
            [new("done", "Done", true)]);

        public static ActivityProviderManifest Manifest(string json) => new("elsa.activity-graph", "1", Json(json));

        public static JsonElement Json(string json)
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
    }

    private sealed class TestAuthoringContext(
        string? tenantId,
        bool canReadProviderPayload,
        bool canAuthorProvider,
        string actorId,
        string? authorizationProfile) : IActivityAuthoringContextAsync
    {
        public bool AllowManage { get; set; } = true;
        public string? TenantId => tenantId;
        public string ActorId => actorId;
        public string AuthorizationProfile => authorizationProfile ?? $"{tenantId ?? "global"}/{canReadProviderPayload}/{canAuthorProvider}";
        public ValueTask<string> GetAuthorizationProfileAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(AuthorizationProfile);
        public ValueTask<bool> CanAuthorProviderAsync(string providerKey, CancellationToken cancellationToken = default) => ValueTask.FromResult(canAuthorProvider);
        public ValueTask<bool> CanReadProviderPayloadAsync(string providerKey, CancellationToken cancellationToken = default) => ValueTask.FromResult(canReadProviderPayload);
        public ValueTask<bool> CanManageActivityDefinitionsAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(AllowManage);
    }

    private sealed class EmptyCapabilityCatalog : IActivityContractCapabilityCatalog
    {
        public IReadOnlyCollection<ActivityContractTypeCapability> Types => [];
    }

    private sealed class NullableStringCapabilityCatalog : IActivityContractCapabilityCatalog
    {
        public IReadOnlyCollection<ActivityContractTypeCapability> Types { get; } =
        [
            new(
                "String",
                "String",
                "Primitives",
                "text",
                new HashSet<Elsa.Primitives.Models.CollectionKind> { Elsa.Primitives.Models.CollectionKind.Single },
                SupportsDurability: true,
                new HashSet<string>(StringComparer.Ordinal) { "elsa.json" })
        ];
    }

    private sealed class FixedIdentityGenerator(string prefix) : IIdentityGenerator
    {
        private int _current;
        public string Generate() => $"{prefix}-{Interlocked.Increment(ref _current)}";
    }

    private sealed class CommitThenThrowForkCommand(IApplyActivityForkCandidateCommand inner) : IApplyActivityForkCandidateCommand
    {
        public async Task<ActivityForkApplyResult> ExecuteAsync(
            ApplyActivityForkCandidateRequest request,
            CancellationToken cancellationToken = default)
        {
            await inner.ExecuteAsync(request, cancellationToken);
            throw new IOException("The committed response was lost.");
        }
    }

    private sealed class CommitThenThrowForkCandidateCommand(ISaveActivityForkCandidateCommand inner)
        : ISaveActivityForkCandidateCommand
    {
        public async Task<ActivityForkCandidate> ExecuteAsync(
            SaveActivityForkCandidateRequest request,
            CancellationToken cancellationToken = default)
        {
            await inner.ExecuteAsync(request, cancellationToken);
            throw new InvalidOperationException("The committed preview response was lost.");
        }
    }

    private sealed class ThrowBeforeCommitForkCommand : IApplyActivityForkCandidateCommand
    {
        public Task<ActivityForkApplyResult> ExecuteAsync(
            ApplyActivityForkCandidateRequest request,
            CancellationToken cancellationToken = default) =>
            throw new IOException("The persistence response is unavailable.");
    }

    private sealed class RefusingForkCommand : IApplyActivityForkCandidateCommand
    {
        public Task<ActivityForkApplyResult> ExecuteAsync(
            ApplyActivityForkCandidateRequest request,
            CancellationToken cancellationToken = default) =>
            throw new ForkWriteRefusal();
    }

    private sealed class ForkWriteRefusal() : SchemaWriteRefusedException(
        "Activities.Design", "1.0.0", "2.0.0", "The fork needs schema version '2.0.0', which this host may not write yet. Nothing was saved.");

    private sealed class NonOverridableActivityTypeKeyPolicy : IActivityTypeKeyPolicy
    {
        public int NormalizeCalls { get; private set; }
        public ActivityTypeKeyRules Rules { get; } = new(
            ServerGenerated: true,
            AllowsPreCreationOverride: false,
            Immutable: true,
            "elsa.user",
            "^elsa\\.user\\.[a-z0-9]+\\.[a-z0-9]+$",
            160,
            "tenantId + activityTypeKey");

        public string Generate(string displayName) => "elsa.user.generated";

        public string NormalizeAndValidateOverride(string activityTypeKey)
        {
            NormalizeCalls++;
            throw new InvalidOperationException("Override normalization must not be called.");
        }
    }

    private sealed class CandidateCatalog : IActivityAuthoringCatalog
    {
        public bool Allowed = true;
        public IReadOnlyList<ActivityAuthoringCatalogEntry> Entries = [];
        public ValueTask<bool> CanReadAsync(CancellationToken ct = default) => ValueTask.FromResult(Allowed);
        public ValueTask<ActivityAuthoringCatalogResult> ListAsync(CancellationToken ct = default) => ValueTask.FromResult(new ActivityAuthoringCatalogResult(Allowed, Entries));
    }
    private sealed class CandidateProjector : IActivityDataSelectionDocumentProjector
    {
        public ValueTask<ActivityDataSelectionDocument?> TryProjectAsync(ActivityProviderManifest manifest, ActivityContract contract, string resourceId, string contractRevision, CancellationToken ct = default) =>
            ValueTask.FromResult<ActivityDataSelectionDocument?>(new("ActivityDefinition", resourceId, contractRevision, null, [], [], []));
    }

    private sealed class CredentialRule : ICredentialLiteralValidator
    {
        public bool Refuses { get; set; }

        public ValueTask<IReadOnlyList<ValidationError>> Validate(Elsa.Workflows.Design.Core.Models.WorkflowDefinitionState state, CancellationToken cancellationToken) =>
            new(Refuses ? [CredentialLiteralFinding.For(state.RootActivity!.NodeId, "ApiKey", "ApiKey")] : []);
    }

    private sealed class RejectedCandidateProjector(bool hiddenVersion) : IActivityDataSelectionDocumentProjector
    {
        public ValueTask<ActivityDataSelectionDocument?> TryProjectAsync(ActivityProviderManifest manifest, ActivityContract contract, string resourceId, string contractRevision, CancellationToken ct = default) =>
            throw new ActivityDataSelectionRejectedException([new("PRIVATE", "PRIVATE", "PRIVATE")])
            {
                Document = new("ActivityDefinition", resourceId, contractRevision,
                    hiddenVersion ? new Elsa.Workflows.Design.Core.Models.ActivityNode("node", "hidden-version", [], []) : null, [], [], [])
            };
    }

    private sealed class StubValidator(TimeProvider timeProvider, bool invalid, Action<ActivityDraftValidationRequest>? callback = null) : IActivityDraftValidator
    {
        public ValueTask<ActivityDraftValidation> ValidateAsync(ActivityDraftValidationRequest request, CancellationToken cancellationToken = default)
        {
            callback?.Invoke(request);
            IReadOnlyList<ActivityDiagnostic> diagnostics = invalid
                ? [new("activity.test.invalid", ActivityDiagnosticSeverity.Error, "Invalid for test.", new("ActivityDraft", request.DraftId), Metadata: new Dictionary<string, string>())]
                : [];
            return ValueTask.FromResult(new ActivityDraftValidation(request.DraftId, request.Revision, !invalid, timeProvider.GetUtcNow(), diagnostics));
        }
    }

    private sealed class MigratingProvider : IActivityProvider
    {
        public MigratingProvider(string key, IEnumerable<ActivityProviderManifestSource>? migratableFrom = null)
        {
            ProviderKey = key;
            MigratableFrom = (migratableFrom ?? []).ToHashSet();
        }

        public string ProviderKey { get; }
        public IReadOnlySet<string> SupportedManifestSchemas { get; } = new HashSet<string> { "1" };
        public HashSet<ActivityProviderManifestSource> MigratableFrom { get; }
        public int MigrationCalls { get; private set; }
        public ActivityProviderAuthoringCapabilities AuthoringCapabilities => new(
            ProviderKey,
            [new("1", true, new HashSet<string> { "1" }) { MigratableFrom = MigratableFrom }],
            new([]));

        public ValueTask<ActivityContractProposal> ProposeContractAsync(ActivityProviderContractProposalRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new ActivityContractProposal([], []));

        public ValueTask<IReadOnlyList<ActivityDiagnostic>> ValidateAsync(ActivityProviderManifest manifest, ActivityContract contract, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyList<ActivityDiagnostic>>([]);

        public ValueTask<ActivityManifestMigration> MigrateAsync(ActivityManifestMigrationRequest request, CancellationToken cancellationToken = default)
        {
            MigrationCalls++;
            return ValueTask.FromResult(new ActivityManifestMigration(new(ProviderKey, request.TargetSchemaVersion, request.Source.Payload.Clone()), []));
        }
    }

    private sealed class ProposalProvider(Func<ActivityProviderContractProposalRequest, ActivityContractProposal> propose) : IActivityProvider
    {
        public int ProposalCalls { get; private set; }
        public string ProviderKey => "elsa.activity-graph";
        public IReadOnlySet<string> SupportedManifestSchemas { get; } = new HashSet<string> { "1" };
        public ActivityProviderAuthoringCapabilities AuthoringCapabilities { get; } = new(
            "Test proposal provider",
            [new("1", true, new HashSet<string> { "1" })],
            new([]));

        public ValueTask<ActivityContractProposal> ProposeContractAsync(ActivityProviderContractProposalRequest request, CancellationToken cancellationToken = default)
        {
            ProposalCalls++;
            return ValueTask.FromResult(propose(request));
        }

        public ValueTask<IReadOnlyList<ActivityDiagnostic>> ValidateAsync(ActivityProviderManifest manifest, ActivityContract contract, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyList<ActivityDiagnostic>>([]);

        public ValueTask<ActivityManifestMigration> MigrateAsync(ActivityManifestMigrationRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new ActivityManifestMigration(new(ProviderKey, request.TargetSchemaVersion, request.Source.Payload.Clone()), []));
    }
}
