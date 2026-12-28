using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Services.Executables;

/// <summary>
/// The rules every <see cref="Core.Contracts.IWorkflowActivationSwitch"/> applies to the activations a switch moves and
/// their source references (#2230), so that the EF switch, which applies them in its transaction, and the in-memory one,
/// which applies them by compare-and-swap, agree. Each reference rule returns the reference as the switch writes it, or
/// <see langword="null"/> when it writes nothing.
/// </summary>
public static class WorkflowActivationSwitchRules
{
    /// <summary>
    /// How many times a switch reads again after a concurrent writer moved what it read, before it fails with "changed
    /// concurrently" having committed nothing: the EF switch's transactions and the in-memory switch's reference
    /// compare-and-swaps alike.
    /// </summary>
    internal const int MaximumAttempts = 16;

    /// <summary>Why the reference of an activation that another one replaced is retired.</summary>
    internal const string ReplacedRetireReason = "activation-replaced";

    /// <summary>Why the reference of an activation that was unpublished is retired.</summary>
    internal const string UnpublishedRetireReason = "publication-unpublished";

    /// <summary>Why the reference of an activation that is not switched on yet, or was reverted, is retired.</summary>
    public const string NotServingRetireReason = "activation-not-serving";

    /// <summary>The activation a successful transition switched off: the one it replaced, unless that is the one it names.</summary>
    internal static string? ReplacedActivation(WorkflowActivationTransition transition) =>
        transition is { Succeeded: true, ReplacedActivationId: { } replaced } &&
        !StringComparer.Ordinal.Equals(replaced, transition.Slot.ActiveActivationId)
            ? replaced
            : null;

    /// <summary>
    /// A new activation's reference, as it is stored before the switch: retired, so that a call that stops before the switch, for
    /// whatever reason, leaves nothing that looks published or holds the artifact. The switch makes it live (<see cref="MakeLive"/>).
    /// </summary>
    internal static WorkflowExecutableSourceReference NotServingYet(WorkflowExecutableSourceReference reference, DateTimeOffset now) =>
        reference.Retire(now, NotServingRetireReason);

    /// <summary>Whether an activation can still be switched on with this stored reference: it serves, or it never has since it was stored or reverted.</summary>
    internal static bool CanServe(WorkflowExecutableSourceReference stored) =>
        stored.DeletedAt is null || StringComparer.Ordinal.Equals(stored.DeletedReason, NotServingRetireReason);

    /// <summary>The refusal of a switch to an activation whose source reference was never stored.</summary>
    internal static InvalidOperationException HasNoReference(string activationId) =>
        new($"Activation '{activationId}' has no source reference to serve.");

    /// <summary>The reference of an activation a switch replaced, retired as replaced unless it is retired already.</summary>
    internal static WorkflowExecutableSourceReference? RetireReplaced(WorkflowExecutableSourceReference current, DateTimeOffset now) =>
        current.DeletedAt is null ? current.Retire(now, ReplacedRetireReason) : null;

    /// <summary>The reference of an activation that was unpublished, retired unless it is retired already.</summary>
    internal static WorkflowExecutableSourceReference? RetireUnpublished(WorkflowExecutableSourceReference current, DateTimeOffset now) =>
        current.DeletedAt is null ? current.Retire(now, UnpublishedRetireReason) : null;

    /// <summary>
    /// The reference of an activation that was reverted, retired so that a retry can serve it again. Only the caller's own
    /// live reference is retired: one with another identity belongs to another activation payload.
    /// </summary>
    internal static WorkflowExecutableSourceReference? RetireReverted(
        WorkflowExecutableSourceReference current,
        WorkflowExecutableSourceReference own,
        DateTimeOffset now) =>
        current.DeletedAt is null && WorkflowExecutableSourceReferenceComparer.SameIdentity(current, own)
            ? current.Retire(now, NotServingRetireReason)
            : null;

    /// <summary>
    /// The reference of the activation a switch turns on, made live. The activation serves from the switch on, so its reference
    /// must hold its artifact against garbage collection.
    /// </summary>
    internal static WorkflowExecutableSourceReference? MakeLive(WorkflowExecutableSourceReference current) =>
        current.DeletedAt is null ? null : current with { DeletedAt = null, DeletedReason = null };
}
