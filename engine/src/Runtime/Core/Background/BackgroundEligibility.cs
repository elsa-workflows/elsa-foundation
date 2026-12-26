using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Primitives.Models;

namespace Elsa.Workflows.Runtime.Core.Background;

/// <summary>
/// The background execution eligibility criteria of ADR 0093 decision 2 that a pinned node shows. The activity author
/// promises the others (completes in one go, no coordinator effects, tolerates a rerun, cancels cooperatively) by
/// declaring <c>[Background]</c>.
/// </summary>
public enum BackgroundEligibilityCriterion
{
    /// <summary>A leaf: no intrinsic, no reusable boundary, no children and no structure.</summary>
    C1 = 1,
    /// <summary>Typed result: a pinned, typed result contract that is not <c>object</c> or <c>Any</c>.</summary>
    C3 = 3,
    /// <summary>Durable result: no stream, transient-resource or non-persistable result or projection.</summary>
    C4 = 4,
    /// <summary>No hidden result: no sensitive or encryption-required result or projection.</summary>
    C5 = 5,
    /// <summary>Variables only through inputs and results: the body does not read or write variables by name.</summary>
    C9 = 9,
    /// <summary>Worker-bound inputs are supported: durable, materializable on the worker and protected.</summary>
    C10 = 10
}

/// <summary>What the eligibility criteria read about one node. A missing contract is refused under C3.</summary>
public sealed record BackgroundEligibilitySubject(string NodeId)
{
    /// <summary>The node's execution placement; only a defined <see cref="ActivityExecutionPlacement.Background"/> is checked.</summary>
    public ActivityExecutionPlacement Placement { get; init; } = ActivityExecutionPlacement.Background;

    /// <summary>The node is an engine intrinsic.</summary>
    public bool IsIntrinsic { get; init; }

    /// <summary>The node is a reusable activity boundary (a placed activity definition).</summary>
    public bool IsReusableBoundary { get; init; }

    /// <summary>The node has an executable structure.</summary>
    public bool HasStructure { get; init; }

    /// <summary>The node has child slots.</summary>
    public bool HasChildren { get; init; }

    /// <summary>The pinned activity contract, or null when the node has none.</summary>
    public ActivityContract? Contract { get; init; }

    /// <summary>The node's compiled input bindings, read by C10.</summary>
    public IReadOnlyDictionary<string, RuntimeInputBinding> InputBindings { get; init; } =
        new Dictionary<string, RuntimeInputBinding>(StringComparer.Ordinal);

    /// <summary>Builds the subject of a pinned node.</summary>
    public static BackgroundEligibilitySubject ForPinnedNode(ExecutableNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new BackgroundEligibilitySubject(node.ExecutableNodeId)
        {
            Placement = node.ExecutionPlacement,
            IsIntrinsic = node.IntrinsicKind is not null,
            HasStructure = node.Structure is not null,
            HasChildren = node.ChildSlots.Count > 0,
            Contract = node.ActivityContract,
            InputBindings = node.InputBindings
        };
    }
}

/// <summary>One background eligibility refusal: <c>VF-BG-001</c>, the failed criterion and a plain reason.</summary>
public sealed record BackgroundEligibilityRefusal(BackgroundEligibilityCriterion? Criterion, string NodeId, string Reason)
{
    /// <summary>The diagnostic code every background eligibility refusal carries.</summary>
    public const string Code = "VF-BG-001";

    /// <summary>The rendered refusal: <c>VF-BG-001 (C9): Background execution is not eligible for activity node '…': …</c>.</summary>
    public string Message => Criterion is { } criterion
        ? $"{Code} ({criterion}): Background execution is not eligible for activity node '{NodeId}': {Reason}."
        : $"{Code}: Background execution is not eligible for activity node '{NodeId}': {Reason}.";

    /// <inheritdoc />
    public override string ToString() => Message;
}

/// <summary>
/// Decides whether a node may be placed in the background (ADR 0093 decision 3). It returns the first failing
/// criterion in the order C1 … C10, then a missing declaration, or null.
/// </summary>
public static class BackgroundEligibility
{
    private delegate string? Criterion(BackgroundEligibilitySubject subject);

    private static readonly (BackgroundEligibilityCriterion Id, Criterion Check)[] PlacementCriteria =
    [
        (BackgroundEligibilityCriterion.C1, IsLeaf),
        (BackgroundEligibilityCriterion.C3, HasTypedResult),
        (BackgroundEligibilityCriterion.C4, HasDurableResult),
        (BackgroundEligibilityCriterion.C5, HasNoHiddenResult),
        (BackgroundEligibilityCriterion.C9, UsesVariablesOnlyThroughInputsAndResults),
        (BackgroundEligibilityCriterion.C10, HasSupportedWorkerBoundInputs)
    ];

    // How the pinned contract says the body uses variables itself (spec 1231 FR-031), or null.
    private static string? VariableSignal(ActivityContract contract)
    {
        if (contract.AccessesWorkflowState)
            return "the activity accesses workflow outputs or identity";
        if (contract.AccessesUndeclaredVariables)
            return "the activity may read and write any visible variable by name";
        var reference = contract.Inputs.Values
            .Where(input => input.VariableReference is not null)
            .OrderBy(input => input.Key, StringComparer.Ordinal)
            .FirstOrDefault();
        return reference is null ? null : ReferenceSignal(reference.Key, reference.VariableReference!.Access);
    }

    private static string ReferenceSignal(string input, ActivityVariableAccess access) =>
        access == ActivityVariableAccess.ReadWrite
            ? $"input '{input}' is a variable reference: the activity reads and writes a workflow variable in its step"
            : $"input '{input}' is a read-only variable reference: the activity reads a workflow variable in its step";

    /// <summary>Checks a node placed in the background.</summary>
    public static BackgroundEligibilityRefusal? Check(BackgroundEligibilitySubject subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        // Preconditions outside C1–C10: the placement is defined and is the background.
        if (!Enum.IsDefined(subject.Placement))
            return new BackgroundEligibilityRefusal(null, subject.NodeId, $"execution placement '{subject.Placement}' is not defined");
        if (subject.Placement != ActivityExecutionPlacement.Background)
            return new BackgroundEligibilityRefusal(null, subject.NodeId, "the node is not placed in the background");

        foreach (var (id, check) in PlacementCriteria)
        {
            if (check(subject) is { } reason)
                return new BackgroundEligibilityRefusal(id, subject.NodeId, reason);
        }

        return subject.Contract!.SupportsBackgroundExecution
            ? null
            : new BackgroundEligibilityRefusal(null, subject.NodeId, "the activity does not declare [Background]");
    }

    private static string? IsLeaf(BackgroundEligibilitySubject subject)
    {
        if (subject.IsIntrinsic)
            return "engine intrinsics cannot run as background activities";
        if (subject.IsReusableBoundary)
            return "reusable activity boundaries are not supported";
        if (subject.HasStructure || subject.HasChildren)
            return "structural activities and nodes with children are not supported";
        return null;
    }

    private static string? HasTypedResult(BackgroundEligibilitySubject subject)
    {
        if (subject.Contract is not { } contract)
            return "the activity has no pinned typed result contract";
        return TypeAliasConvention.IsAny(contract.Result.Type.Alias) ? "untyped object results are not supported" : null;
    }

    private static string? HasDurableResult(BackgroundEligibilitySubject subject)
    {
        var result = subject.Contract!.Result;
        if (IsLiveResource(result.Type) ||
            result.Projections.Values.Select(projection => projection.EffectiveSourceRepresentation)
                .Prepend(result.EffectiveSourceRepresentation)
                .Any(representation => representation == ValueRepresentation.TransientResource) ||
            ResultPolicies(result).Any(policy => !policy.IsPersistable))
            return "transient result values are not supported";
        return null;
    }

    private static string? HasNoHiddenResult(BackgroundEligibilitySubject subject) =>
        ResultPolicies(subject.Contract!.Result).Any(policy => policy.HidesValue())
            ? "sensitive or encryption-required result values are not supported"
            : null;

    // C9: a background step has no variable session (ADR 0093 Limits).
    private static string? UsesVariablesOnlyThroughInputsAndResults(BackgroundEligibilitySubject subject) =>
        VariableSignal(subject.Contract!) is { } signal
            ? $"{signal}; variables reach a background step only through its inputs and output captures"
            : null;

    private static string? HasSupportedWorkerBoundInputs(BackgroundEligibilitySubject subject)
    {
        foreach (var input in subject.Contract!.Inputs.Values.OrderBy(input => input.Key, StringComparer.Ordinal))
        {
            if (input.IsStructureInput)
                continue;
            var binding = subject.InputBindings.GetValueOrDefault(input.Key);
            // A secret reference travels as a withheld reference and resolves at worker activation. Nothing travels for
            // an input that is neither bound nor defaulted: the compiler pins it as an absent literal.
            if (binding?.Source == RuntimeInputBindingSource.SecretRead ||
                (binding is null && !input.HasDefault) ||
                binding is { Source: RuntimeInputBindingSource.Literal, Literal.Presence: ValuePresence.Absent })
                continue;
            if (!input.Policy.IsPersistable)
                return $"input '{input.Key}' has no durable representation to carry it to a worker";
            if (IsLiveResource(input.Type) || (binding is not null && IsLiveResource(binding.TargetType)))
                return $"input '{input.Key}' is a live resource that cannot be materialized on a worker";
            if (input.Policy.HidesValue() || binding?.EffectivePolicy.HidesValue() == true)
                return $"input '{input.Key}' is sensitive or encryption-required and would lose its protection on the way to a worker; bind it to a secret reference instead";
        }

        return null;
    }

    // A stream is pinned under its canonical CLR alias (System.IO.Stream), which the representation defaults do not
    // map to a transient resource, so both spellings are read here.
    private static bool IsLiveResource(ValueTypeDescriptor type) =>
        ValueRepresentationDefaults.Infer(type) == ValueRepresentation.TransientResource ||
        StringComparer.Ordinal.Equals(type.Alias, typeof(Stream).FullName);

    private static IEnumerable<ActivityValuePolicy> ResultPolicies(ActivityResultContract result) =>
        result.Projections.Values.Select(projection => projection.Policy).Prepend(result.Policy);
}
