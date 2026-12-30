namespace Elsa.Actors.Durable;

internal readonly record struct InlineRootResult(InlineRootDisposition Disposition, InstanceStatus? Status = null,
    Elsa.Actors.Core.RefusalReason? RefusalReason = null);
