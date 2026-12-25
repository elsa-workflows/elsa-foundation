using System.Text.Json;
using Elsa.Activities;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Background;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests.Background;

/// <summary>
/// Spec 1230 (ADR 0093 decision 3): one component decides background eligibility from what a node pins. Each test builds
/// a subject that fails exactly one criterion and checks that the refusal names it.
/// </summary>
public sealed class BackgroundEligibilityTests
{
    [Fact]
    public void An_eligible_leaf_passes() => Assert.Null(BackgroundEligibility.Check(Subject()));

    [Fact]
    public void C1_refuses_intrinsics_boundaries_and_nodes_with_a_structure_or_children()
    {
        AssertRefused(BackgroundEligibilityCriterion.C1, Subject() with { IsIntrinsic = true }, "intrinsics");
        AssertRefused(BackgroundEligibilityCriterion.C1, Subject() with { IsReusableBoundary = true }, "reusable");
        AssertRefused(BackgroundEligibilityCriterion.C1, Subject() with { HasStructure = true }, "structural");
        AssertRefused(BackgroundEligibilityCriterion.C1, Subject() with { HasChildren = true }, "children");
    }

    [Fact]
    public void C3_refuses_a_missing_contract_and_untyped_results()
    {
        AssertRefused(BackgroundEligibilityCriterion.C3, Subject() with { Contract = null }, "typed result contract");
        AssertRefused(BackgroundEligibilityCriterion.C3, Subject(Contract(result: Result("Object"))), "untyped");
        AssertRefused(BackgroundEligibilityCriterion.C3, Subject(Contract(result: Result("Any"))), "untyped");
    }

    [Fact]
    public void C4_refuses_stream_transient_and_non_persistable_results()
    {
        AssertRefused(BackgroundEligibilityCriterion.C4, Subject(Contract(result: Result("Stream"))), "transient");
        AssertRefused(BackgroundEligibilityCriterion.C4, Subject(Contract(result: Result(typeof(Stream).FullName!))), "transient");
        AssertRefused(BackgroundEligibilityCriterion.C4,
            Subject(Contract(result: Result("Int32", projection: new ActivityResultProjectionContract(
                "Handle", "$.handle", new("Int32"), true, ActivityValuePolicy.Default, ValueRepresentation.TransientResource)))), "transient");
        AssertRefused(BackgroundEligibilityCriterion.C4,
            Subject(Contract(result: Result("Int32", policy: ActivityValuePolicy.Default with { IsPersistable = false }))), "transient");
    }

    [Fact]
    public void C5_refuses_hidden_results()
    {
        AssertRefused(BackgroundEligibilityCriterion.C5,
            Subject(Contract(result: Result("Int32", policy: ActivityValuePolicy.Default with { IsSensitive = true }))), "sensitive");
        AssertRefused(BackgroundEligibilityCriterion.C5,
            Subject(Contract(result: Result("Int32", policy: ActivityValuePolicy.Default with { RequiresEncryption = true }))), "encryption");
    }

    // Spec 1231 T032 (FR-030, SC-005): a background step has no variable session.
    [Fact]
    public void C9_refuses_an_activity_that_uses_variables_or_run_state_itself()
    {
        const string explanation = "variables reach a background step only through its inputs and output captures";
        foreach (var (contract, reason) in new[]
        {
            (Contract(accessesUndeclaredVariables: true), "any visible variable by name"),
            (Contract(accessesWorkflowState: true), "workflow outputs or identity"),
            (Contract(inputs: [ReferenceInput("Balance", ActivityVariableAccess.ReadWrite)]), "input 'Balance' is a variable reference"),
            (Contract(inputs: [ReferenceInput("Currency", ActivityVariableAccess.Read)]), "input 'Currency' is a read-only variable reference")
        })
        {
            AssertRefused(BackgroundEligibilityCriterion.C9, Subject(contract), reason);
            AssertRefused(BackgroundEligibilityCriterion.C9, Subject(contract), explanation);
        }
    }

    [Fact]
    public void C10_refuses_inputs_that_cannot_travel_to_a_worker()
    {
        AssertRefused(BackgroundEligibilityCriterion.C10,
            Subject(Contract(inputs: [Input("payload", "String", ActivityValuePolicy.Default with { IsPersistable = false })])),
            "no durable representation");
        AssertRefused(BackgroundEligibilityCriterion.C10,
            Subject(Contract(inputs: [Input("content", "Stream")])), "cannot be materialized");
        AssertRefused(BackgroundEligibilityCriterion.C10,
            Subject(Contract(inputs: [Input("content", "System.IO.Stream")])), "cannot be materialized");
        AssertRefused(BackgroundEligibilityCriterion.C10,
            Subject(Contract(inputs: [Input("password", "String", ActivityValuePolicy.Default with { IsSensitive = true })])),
            "lose its protection");
    }

    [Fact]
    public void C10_admits_secret_references_unbound_inputs_and_Any_inputs()
    {
        var secretInput = Input("token", "String", ActivityValuePolicy.Default with { IsSensitive = true, RequiresEncryption = true }, hasDefault: false);
        var secretRead = new RuntimeInputBinding("token", new ValueTypeDescriptor("String"),
            new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive: true, requiresEncryption: true),
            RuntimeInputBindingSource.SecretRead, secret: new RuntimeSecretReference("payments.api-key"));
        Assert.Null(BackgroundEligibility.Check(Subject(Contract(inputs: [secretInput])) with
        {
            InputBindings = new Dictionary<string, RuntimeInputBinding>(StringComparer.Ordinal) { ["token"] = secretRead }
        }));

        Assert.Null(BackgroundEligibility.Check(Subject(Contract(inputs: [Input("content", "Stream", hasDefault: false)]))));
        // The shape the compiler pins for an unbound optional input: an absent literal, so nothing travels.
        var sensitive = new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive: true, requiresEncryption: false);
        var absent = new RuntimeInputBinding("password", new ValueTypeDescriptor("String"), sensitive, RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Absent(new ValueTypeDescriptor("String"), sensitive));
        Assert.Null(BackgroundEligibility.Check(Subject(Contract(inputs: [Input("password", "String", ActivityValuePolicy.Default with { IsSensitive = true }, hasDefault: false)])) with
        {
            InputBindings = new Dictionary<string, RuntimeInputBinding>(StringComparer.Ordinal) { ["password"] = absent }
        }));
        Assert.Null(BackgroundEligibility.Check(Subject(Contract(inputs: [Input("document", "Any")]))));
    }

    [Fact]
    public void An_undeclared_activity_is_refused_after_every_criterion()
    {
        var refusal = BackgroundEligibility.Check(Subject(Contract(supportsBackgroundExecution: false)));

        Assert.NotNull(refusal);
        Assert.Null(refusal.Criterion);
        Assert.Equal("VF-BG-001: Background execution is not eligible for activity node 'node-1': the activity does not declare [Background].", refusal.Message);
        AssertRefused(BackgroundEligibilityCriterion.C3, Subject(Contract(result: Result("Any"), supportsBackgroundExecution: false)), "untyped");
    }

    [Fact]
    public void Several_failing_criteria_report_the_first()
    {
        var contract = Contract(inputs: [Input("content", "Stream")],
            result: Result("Int32", policy: ActivityValuePolicy.Default with { IsSensitive = true }), accessesUndeclaredVariables: true);

        AssertRefused(BackgroundEligibilityCriterion.C1, Subject(contract) with { HasChildren = true }, "children");
        AssertRefused(BackgroundEligibilityCriterion.C5, Subject(contract), "sensitive");
        AssertRefused(BackgroundEligibilityCriterion.C9,
            Subject(Contract(inputs: [Input("content", "Stream")], accessesUndeclaredVariables: true)), "variables");
    }

    [Fact]
    public void Placement_preconditions_come_first()
    {
        var undefined = BackgroundEligibility.Check(Subject() with { HasChildren = true, Placement = (ActivityExecutionPlacement)42 });
        Assert.Contains("execution placement '42' is not defined", undefined!.Message, StringComparison.Ordinal);
        Assert.Null(undefined.Criterion);

        var inline = BackgroundEligibility.Check(Subject() with { Placement = ActivityExecutionPlacement.Inline });
        Assert.Contains("not placed in the background", inline!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_refusal_renders_the_code_and_the_criterion()
    {
        var refusal = new BackgroundEligibilityRefusal(BackgroundEligibilityCriterion.C9, "n1", "the activity reads variables by name");

        Assert.Equal("VF-BG-001 (C9): Background execution is not eligible for activity node 'n1': the activity reads variables by name.", refusal.Message);
    }

    private static void AssertRefused(BackgroundEligibilityCriterion criterion, BackgroundEligibilitySubject subject, string reason)
    {
        var refusal = BackgroundEligibility.Check(subject);
        Assert.NotNull(refusal);
        Assert.Equal(criterion, refusal.Criterion);
        Assert.StartsWith($"VF-BG-001 ({criterion}): Background execution is not eligible for activity node 'node-1': ", refusal.Message, StringComparison.Ordinal);
        Assert.Contains(reason, refusal.Message, StringComparison.Ordinal);
    }

    private static BackgroundEligibilitySubject Subject(ActivityContract? contract = null) => new("node-1") { Contract = contract ?? Contract() };

    private static ActivityContract Contract(
        IEnumerable<ActivityInputContract>? inputs = null,
        ActivityResultContract? result = null,
        bool supportsBackgroundExecution = true,
        bool accessesUndeclaredVariables = false,
        bool accessesWorkflowState = false) => new(
        "Tests.Leaf", "1.0.0", "elsa.activity-registry", JsonSerializer.SerializeToElement(new { type = "Tests.Leaf" }),
        inputs ?? [], result ?? Result("Int32"), ["Done"], new ActivityActivationRequirement("elsa.activity-registry", "Tests.Leaf"),
        SideEffectProfile.External, supportsBackgroundExecution, accessesUndeclaredVariables, accessesWorkflowState);

    private static ActivityInputContract ReferenceInput(string key, ActivityVariableAccess access) =>
        new(key, key, new ValueTypeDescriptor(ActivityInputVariableReference.TypeAlias), isRequired: true, isNullable: false, hasDefault: false,
            defaultValue: null, ActivityValuePolicy.Default)
        {
            VariableReference = new ActivityInputVariableReference(access, new ValueTypeDescriptor("Decimal"))
        };

    private static ActivityResultContract Result(string alias, ActivityValuePolicy? policy = null, ActivityResultProjectionContract? projection = null) =>
        new(new ValueTypeDescriptor(alias), true, policy ?? ActivityValuePolicy.Default, projection is null ? [] : [projection]);

    private static ActivityInputContract Input(string key, string alias, ActivityValuePolicy? policy = null, bool hasDefault = true) =>
        new(key, key, new ValueTypeDescriptor(alias), isRequired: false, isNullable: true, hasDefault: hasDefault,
            defaultValue: hasDefault ? JsonSerializer.SerializeToElement<object?>(null) : null, policy ?? ActivityValuePolicy.Default);
}
