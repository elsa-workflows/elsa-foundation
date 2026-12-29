using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Design.Tests.Infrastructure;
using Elsa.Workflows.Design.Validations.Core;
using Elsa.Workflows.Design.Validations.Core.Events;
using Elsa.Workflows.Design.Validations.Validators;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Design.Tests.Infrastructure.UpdateDraftTestKit;

namespace Elsa.Workflows.Design.Tests.Unit;

/// <summary>
/// End-to-end exercise of the validation lifecycle, driven through
/// the single coarse <see cref="Persistence.Core.Contracts.IUpdateDraftCommand"/>. Errors are
/// derived state (no persisted sibling): introducing a forbidden condition makes the derived error
/// set (read on demand via the <see cref="DraftValidationGate"/>) carry the error; removing the
/// condition makes the next derivation clear it (recomputed wholesale, not appended).
/// </summary>
/// <remarks>
/// Uses the actual <see cref="VariableUniquenessValidator"/> wired into the
/// <c>CapturingEventPublisher.OnPublish</c> hook — this exercises the validator's real logic
/// end-to-end against every <c>DraftValidating</c> pass, including the one the gate helper
/// (<c>DeriveValidationErrorsAsync</c>) fires when it recomputes errors on demand.
/// </remarks>
public sealed class ValidationLifecycleTests
{
    [Fact]
    public async Task Validation_error_lifecycle_round_trips_through_the_derive_port()
    {
        using var host = await WorkflowsDesignTestHost.CreateAsync();

        // Wire the real VariableUniquenessValidator into the capturing publisher's hook so every
        // DraftValidating dispatch runs the production validator code against the snapshot.
        var validator = new VariableUniquenessValidator(
            BaselineValidatorTests.ValidatorTestHelpers.Options(),
            BaselineValidatorTests.ValidatorTestHelpers.Walker(),
            BaselineValidatorTests.ValidatorTestHelpers.StructureService());
        host.EventPublisher.OnPublish = evt =>
        {
            if (evt is DraftValidating validating)
                foreach (var error in validator.Validate(validating.Draft, CancellationToken.None).GetAwaiter().GetResult())
                    validating.Errors.Add(error);
        };

        var draftId = await SeedEmptyDraft(host);

        // 1. Desired state has duplicate variable names, so the validator emits an error.
        await Update(host, draftId, State(Node("start"), [Variable("v1", "duplicate"), Variable("v2", "Duplicate")]));

        await AssertDerivedErrors(host, draftId, expectedTypes: ["Variables/Uniqueness"]);

        // 2. Rename one variable; the next validation pass recomputes the error set wholesale.
        await Update(host, draftId, State(Node("start"), [Variable("v1", "duplicate"), Variable("v2", "unique")]));

        await AssertDerivedErrors(host, draftId, expectedTypes: []);
    }

    [Fact]
    public async Task Saving_a_draft_changed_or_not_publishes_only_the_validation_pair()
    {
        using var host = await WorkflowsDesignTestHost.CreateAsync();
        var draftId = await SeedEmptyDraft(host);
        var state = State(Node("start"), [Variable("v1", "MyVar")]);
        var before = host.EventPublisher.CapturedEvents.Count;

        await Update(host, draftId, state);
        await Update(host, draftId, state);

        Assert.Equal([typeof(DraftValidating), typeof(DraftValidated), typeof(DraftValidating), typeof(DraftValidated)],
            host.EventPublisher.CapturedEvents.Skip(before).Select(published => published.GetType()));
    }

    private static async Task AssertDerivedErrors(WorkflowsDesignTestHost host, string draftId, string[] expectedTypes)
    {
        // Errors are derived on demand through the gate (DeriveValidationErrorsAsync), which
        // publishes DraftValidating on the loaded draft and reads the accumulated errors back —
        // replacing the former store derive-port. Load the current draft first, then derive.
        using var scope = host.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IWorkflowDefinitionDraftStore>();
        var draft = await store.FindByIdAsync(draftId);
        Assert.NotNull(draft);
        var errors = await host.EventPublisher.DeriveValidationErrorsAsync(draft!, CancellationToken.None);

        var actualTypes = errors.Select(e => e.Type).ToArray();

        Assert.Equal(expectedTypes.Length, actualTypes.Length);
        foreach (var expected in expectedTypes)
            Assert.Contains(expected, actualTypes);
    }
}
