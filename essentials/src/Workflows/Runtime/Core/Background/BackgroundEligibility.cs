using System.Reflection;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Background;

/// <summary>The background execution eligibility criteria of ADR 0093 decision 2.</summary>
public enum BackgroundEligibilityCriterion
{
    /// <summary>A leaf: a CLR activity that is no intrinsic, no reusable boundary, has no children and is not structural.</summary>
    C1 = 1,
    /// <summary>Completes in one go: not stateful and no checkpoint participant.</summary>
    C2,
    /// <summary>Typed result: a pinned, typed result contract that is not <c>object</c> or <c>Any</c>.</summary>
    C3,
    /// <summary>Durable result: no stream, transient-resource or non-persistable result or projection.</summary>
    C4,
    /// <summary>No hidden result: no sensitive or encryption-required result or projection.</summary>
    C5,
    /// <summary>No coordinator effects from the body (checked on the worker, after the body ran).</summary>
    C6,
    /// <summary>Tolerates running more than once (declared by the activity author).</summary>
    C7,
    /// <summary>Cancels cooperatively (declared by the activity author).</summary>
    C8,
    /// <summary>Variables only through inputs and results: the body does not read or write variables by name.</summary>
    C9,
    /// <summary>Worker-bound inputs are supported: durable, materializable on the worker and protected.</summary>
    C10
}

/// <summary>
/// What the eligibility criteria read about one node. Each caller builds it from what it knows. C6 runs only when
/// <see cref="StagedCoordinatorEffects"/> is set, on the worker. A missing CLR type is refused under C1 and a missing
/// contract under C3, unless <see cref="TypeCheckedAtRunTime"/> defers the CLR-type checks at publication.
/// </summary>
public sealed record BackgroundEligibilitySubject(string NodeId)
{
    /// <summary>The node's execution placement; only a defined <see cref="ActivityExecutionPlacement.Background"/> is checked.</summary>
    public ActivityExecutionPlacement Placement { get; init; } = ActivityExecutionPlacement.Background;

    /// <summary>The CLR activity type, or null when the node's type is not a registered CLR activity.</summary>
    public Type? ActivityType { get; init; }

    /// <summary>
    /// The CLR type is not known to this host but is checked again where the node runs. Template placement sets it
    /// when the publishing host does not register a template node's runtime type (a design-only shell): the criteria
    /// that read the contract and node shape still apply (C9's contract-visible signals too, see
    /// <see cref="TouchesVariables"/>), and the ones that need the CLR type (the CLR checks in C1, C2, the CLR-only
    /// part of C9 and the CLR parts of C3 and C4) are left to admission and the worker, which always re-check them. Only publication honours it:
    /// <see cref="BackgroundEligibility.CheckRunTime"/> ignores it, so a run-time subject without a CLR type is refused.
    /// </summary>
    public bool TypeCheckedAtRunTime { get; init; }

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

    /// <summary>
    /// The pinned contract says the body touches variables through its step session (spec 1231 FR-031): the type is marked
    /// <c>[AccessesUndeclaredVariables]</c> or is an engine script activity, or an input is a variable reference. C9 reads
    /// it even when <see cref="TypeCheckedAtRunTime"/> defers the CLR-type checks, since the contract carries it.
    /// </summary>
    public bool TouchesVariables => Contract is { } contract && (contract.AccessesUndeclaredVariables || contract.HasVariableReferenceInputs || contract.AccessesWorkflowState);

    /// <summary>Whether the body staged a workflow dispatch or published stimuli. Null before the body ran.</summary>
    public bool? StagedCoordinatorEffects { get; init; }

    /// <summary>
    /// Builds the run-time subject of a pinned node, resolving its CLR activity type from the pinned activation
    /// capability as the worker does. An unresolvable capability leaves the type unknown, which C1 refuses.
    /// </summary>
    public static BackgroundEligibilitySubject ForPinnedNode(ExecutableNode node, IWellKnownTypeRegistry typeRegistry)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(typeRegistry);
        var activityType = node.ActivityContract is { } contract &&
                           typeRegistry.TryGetTypeOrDefault(contract.Activation.Capability, out var resolved) &&
                           typeof(IActivity).IsAssignableFrom(resolved)
            ? resolved
            : null;
        return ForPinnedNode(node, activityType);
    }

    /// <summary>Builds the run-time subject of a pinned node and, when known, its CLR activity type.</summary>
    public static BackgroundEligibilitySubject ForPinnedNode(ExecutableNode node, Type? activityType)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new BackgroundEligibilitySubject(node.ExecutableNodeId)
        {
            Placement = node.ExecutionPlacement,
            ActivityType = activityType,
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
/// The one place that decides background execution eligibility (ADR 0093 decision 3). Publication, background
/// admission and the background worker call it; no other code decides eligibility. Each entry point returns the first
/// failing criterion in the order C1 … C10, or null.
/// </summary>
/// <remarks>
/// C7 and C8 cannot be checked by code: the activity author promises them by declaring
/// <see cref="BackgroundExecutionSafeAttribute"/>. That declaration is checked after the engine-checked criteria, so a
/// refusal names the concrete criterion a node fails before it reports a missing declaration.
/// </remarks>
public static class BackgroundEligibility
{
    private delegate string? Criterion(BackgroundEligibilitySubject subject);

    private static readonly (BackgroundEligibilityCriterion Id, Criterion Check)[] PlacementCriteria =
    [
        (BackgroundEligibilityCriterion.C1, IsLeaf),
        (BackgroundEligibilityCriterion.C2, CompletesInOneGo),
        (BackgroundEligibilityCriterion.C3, HasTypedResult),
        (BackgroundEligibilityCriterion.C4, HasDurableResult),
        (BackgroundEligibilityCriterion.C5, HasNoHiddenResult),
        (BackgroundEligibilityCriterion.C9, UsesVariablesOnlyThroughInputsAndResults),
        (BackgroundEligibilityCriterion.C10, HasSupportedWorkerBoundInputs)
    ];

    /// <summary>
    /// The publication check of a node placed in the background: C1–C5, C9, C10 and the declaration. Publication
    /// knows the authored node, its CLR type and the contract it is about to pin.
    /// </summary>
    public static BackgroundEligibilityRefusal? CheckPublication(BackgroundEligibilitySubject subject) =>
        Check(subject, includeCoordinatorEffects: false);

    /// <summary>
    /// The run-time re-check at admission and on the worker: the same criteria as publication, and C6 when the subject
    /// says whether the body staged coordinator effects.
    /// </summary>
    public static BackgroundEligibilityRefusal? CheckRunTime(BackgroundEligibilitySubject subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        // Run time is where deferred type checks land, so nothing may be deferred from here.
        return Check(subject with { TypeCheckedAtRunTime = false }, includeCoordinatorEffects: true);
    }

    /// <summary>
    /// C9 as one predicate over the CLR type (ADR 0093 C9, spec 1231 FR-030): the body reads or writes workflow variables
    /// itself. That is a structural reader (<c>IRuntimeScopedVariableReader</c>), a type marked
    /// <c>[AccessesUndeclaredVariables]</c> or an engine script activity (<c>IStepVariableSessionConsumer</c>), or a type
    /// with a <c>VariableReference&lt;T&gt;</c> or <c>ReadOnlyVariableReference&lt;T&gt;</c> input (Q2: a read-only one too).
    /// </summary>
    public static bool AccessesVariablesByName(Type activityType) => VariableSignal(activityType) is not null;

    // The C9 signal of a CLR type, named for the refusal, or null.
    private static string? VariableSignal(Type activityType)
    {
        ArgumentNullException.ThrowIfNull(activityType);
        if (typeof(IRuntimeScopedVariableReader).IsAssignableFrom(activityType))
            return "the activity reads variables by name";
        if (AccessesWorkflowStateAttribute.IsAccessedBy(activityType))
            return "the activity accesses workflow outputs or identity ([AccessesWorkflowState], or an engine script activity)";
        if (VariableReferenceTypes.AccessesUndeclaredVariables(activityType))
            return "the activity type may read and write any visible variable by name ([AccessesUndeclaredVariables], or an engine script activity)";
        // Only [ActivityInput] properties, as the scanner and the contract count them, named by their contract key.
        foreach (var property in activityType.GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(property => property.Name, StringComparer.Ordinal))
        {
            if (Attribute.GetCustomAttribute(property, typeof(ActivityInputAttribute), inherit: true) is not ActivityInputAttribute input)
                continue;
            if (VariableReferenceTypes.TryGet(property.PropertyType, out var access, out _))
                return ReferenceSignal(input.Key ?? property.Name, access);
        }

        return null;
    }

    // The C9 signal the pinned contract shows, named for the refusal, or null (spec 1231 FR-031).
    private static string? ContractVariableSignal(ActivityContract contract)
    {
        if (contract.AccessesWorkflowState)
            return "the activity accesses workflow outputs or identity";
        if (contract.AccessesUndeclaredVariables)
            return "the activity type may read and write any visible variable by name ([AccessesUndeclaredVariables], or an engine script activity)";
        var reference = contract.Inputs.Values
            .Where(input => input.VariableReference is not null)
            .OrderBy(input => input.Key, StringComparer.Ordinal)
            .FirstOrDefault();
        return reference is null ? null : ReferenceSignal(reference.Key, reference.VariableReference!.Access);
    }

    private static string ReferenceSignal(string input, ActivityVariableAccess access) =>
        access == ActivityVariableAccess.ReadWrite
            ? $"input '{input}' is a VariableReference: the activity reads and writes a workflow variable in its step"
            : $"input '{input}' is a ReadOnlyVariableReference: the activity reads a workflow variable in its step";

    private static BackgroundEligibilityRefusal? Check(BackgroundEligibilitySubject subject, bool includeCoordinatorEffects)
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

            // C6 sits between C5 and C9 in criterion order; it is a run-time fact about the body.
            if (id == BackgroundEligibilityCriterion.C5 && includeCoordinatorEffects && subject.StagedCoordinatorEffects == true)
                return new BackgroundEligibilityRefusal(BackgroundEligibilityCriterion.C6, subject.NodeId,
                    "the body staged a workflow dispatch or published stimuli; those effects belong to the coordinator");
        }

        return DeclaresBackgroundExecutionSafe(subject)
            ? null
            : new BackgroundEligibilityRefusal(null, subject.NodeId, "the activity type does not declare BackgroundExecutionSafe");
    }

    private static string? IsLeaf(BackgroundEligibilitySubject subject)
    {
        if (subject.IsIntrinsic)
            return "engine intrinsics cannot run as background activities";
        if (subject.IsReusableBoundary)
            return "reusable activity boundaries are not supported";
        if (subject.HasStructure || subject.HasChildren)
            return "structural activities and nodes with children are not supported";
        if (subject.ActivityType is not { } type)
            return subject.TypeCheckedAtRunTime ? null : "the activity type is not a registered CLR activity";
        if (type.IsDefined(typeof(ActivityStructureAttribute), inherit: false) ||
            typeof(IRuntimeStructuralActivity).IsAssignableFrom(type) ||
            typeof(IRuntimeActivityChildCompletionHandler).IsAssignableFrom(type) ||
            typeof(IRuntimeActivityChildFaultHandler).IsAssignableFrom(type) ||
            typeof(IRuntimeActivityChildOutcomeHandler).IsAssignableFrom(type) ||
            typeof(IRuntimeActivityChildNotificationHandler).IsAssignableFrom(type))
            return "structural activities and nodes with children are not supported";
        return null;
    }

    private static string? CompletesInOneGo(BackgroundEligibilitySubject subject)
    {
        if (subject.ActivityType is not { } type)
            return null;
        if (typeof(IStatefulActivity).IsAssignableFrom(type))
            return "stateful activities are not supported";
        if (typeof(IRuntimeActivityCheckpointParticipant).IsAssignableFrom(type))
            return "checkpoint-participating activities are not supported";
        return null;
    }

    private static string? HasTypedResult(BackgroundEligibilitySubject subject)
    {
        if (subject.Contract is not { } contract)
            return "the activity has no pinned typed result contract";
        if ((subject.ActivityType is { } type && FindResultType(type) == typeof(object)) ||
            TypeAliasConvention.IsAny(contract.Result.Type.Alias))
            return "untyped object results are not supported";
        return null;
    }

    private static string? HasDurableResult(BackgroundEligibilitySubject subject)
    {
        var result = subject.Contract!.Result;
        var resultType = subject.ActivityType is { } type ? FindResultType(type) : null;
        if ((resultType is not null && typeof(Stream).IsAssignableFrom(resultType)) ||
            IsLiveResource(result.Type) ||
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

    // C9: a background step has no variable session (ADR 0093 Limits). The contract-visible signals are checked whenever the
    // contract is there, also at a placement that defers the CLR type; the type-only ones when the type is known.
    private static string? UsesVariablesOnlyThroughInputsAndResults(BackgroundEligibilitySubject subject)
    {
        var signal = (subject.TouchesVariables ? ContractVariableSignal(subject.Contract!) : null)
                     ?? (subject.ActivityType is { } type ? VariableSignal(type) : null);
        return signal is null
            ? null
            : $"{signal}; variables reach a background step only through its inputs and output captures";
    }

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

    private static bool DeclaresBackgroundExecutionSafe(BackgroundEligibilitySubject subject) =>
        subject.Contract?.SupportsBackgroundExecution == true &&
        (subject.ActivityType is null
            ? subject.TypeCheckedAtRunTime
            : subject.ActivityType.GetCustomAttribute<BackgroundExecutionSafeAttribute>() is not null);

    private static IEnumerable<ActivityValuePolicy> ResultPolicies(ActivityResultContract result) =>
        result.Projections.Values.Select(projection => projection.Policy).Prepend(result.Policy);

    private static Type? FindResultType(Type activityType)
    {
        var results = activityType.GetInterfaces()
            .Where(candidate => candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IActivityResult<>))
            .Select(candidate => candidate.GetGenericArguments()[0])
            .Distinct()
            .ToArray();
        return results.Length == 1 ? results[0] : null;
    }
}
