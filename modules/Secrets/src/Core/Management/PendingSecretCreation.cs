namespace Elsa.Secrets.Core.Management;

/// <summary>
/// A single write awaiting its owner's save. Commit after the save, or roll back within the same
/// service scope if the save failed and no stored owner uses this secret. Neither action can be repeated.
/// </summary>
public sealed class PendingSecretCreation(Func<Task> rollBack)
{
    private Func<Task>? _rollBack = rollBack ?? throw new ArgumentNullException(nameof(rollBack));

    public void Commit() => Interlocked.Exchange(ref _rollBack, null);

    /// <summary>Withdraws only the unchanged creation. This must outlive cancellation of the failed request.</summary>
    public Task RollBackAsync() => Interlocked.Exchange(ref _rollBack, null)?.Invoke() ?? Task.CompletedTask;
}
