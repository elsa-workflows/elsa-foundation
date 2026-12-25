namespace Elsa.Workflows.Runtime.Core.Models;

/// <param name="DeliveredCount">Requests whose every recipient was reached or cancelled.</param>
/// <param name="FailedCount">Requests whose failure was recorded; all but permanent failures are retried.</param>
/// <param name="SupersededCount">Requests that another deliverer took over, so this one recorded nothing for them.</param>
public sealed record RuntimePostCommitOutboxProcessResult(int DeliveredCount, int FailedCount, int SupersededCount);
