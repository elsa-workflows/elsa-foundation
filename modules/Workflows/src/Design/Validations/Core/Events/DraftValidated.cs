using Elsa.Events.Core.Contracts;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;

namespace Elsa.Workflows.Design.Validations.Core.Events;

/// <summary>
/// Lifecycle counterpart to <see cref="DraftValidating"/>. Fires after a validated Draft is
/// created, cloned or updated and that write is committed; the errors are derived, not persisted. Subscribers
/// (UI push, audit, telemetry) react to "validation just landed" — they don't feed back.
/// </summary>
/// <remarks>
/// <para>
/// Lifecycle events default to the <c>Background</c> publishing strategy.
/// The mutation pipeline returns to the caller before subscribers process this event; an
/// in-process channel + a hosted-task worker (<c>BackgroundEventPublisher</c>) deliver each
/// subscriber sequentially.
/// </para>
/// <para>
/// <see cref="Draft"/> is the same post-mutation snapshot validators saw on
/// <see cref="DraftValidating"/>. <see cref="Errors"/> is the derived error set —
/// empty if validation found no issues.
/// </para>
/// </remarks>
public sealed class DraftValidated(IWorkflowDefinitionDraft draft, IReadOnlyList<ValidationError> errors) : IEvent
{
    public IWorkflowDefinitionDraft Draft { get; } = draft;

    public IReadOnlyList<ValidationError> Errors { get; } = errors;

    public bool HasErrors => Errors.Count > 0;
}
