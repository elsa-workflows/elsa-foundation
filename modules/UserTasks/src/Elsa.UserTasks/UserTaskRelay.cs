using Elsa.Workflows.Runtime.Core.UserTasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.UserTasks;

/// <summary>Reconciles the journal every second while the shell runs, a page of accepted answers and a page of open tasks at a time.</summary>
internal sealed class UserTaskRelay(UserTaskJournals journals, UserTaskReconciler reconciler, TimeProvider clock, ILogger<UserTaskRelay> logger)
{
    private const int PageSize = 25;
    private static readonly TimeSpan ScanDelay = TimeSpan.FromSeconds(1);

    private CancellationTokenSource? _stop;
    private Task? _relay;

    internal async Task StartAsync(CancellationToken cancellationToken)
    {
        await RequireJournalAsync(cancellationToken);
        _stop = new CancellationTokenSource();
        _relay = RunAsync(_stop.Token);
    }

    internal async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_stop is null) return;
        try
        {
            await _stop.CancelAsync();
            if (_relay is not null) await _relay.WaitAsync(cancellationToken);
        }
        finally
        {
            _stop.Dispose();
            _stop = null;
        }
    }

    private async Task RequireJournalAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var scope = await journals.CreateScopeAsync();
        _ = UserTaskJournals.Get(scope);
        _ = scope.ServiceProvider.GetRequiredService<IUserTaskAccess>();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        string? afterAccepted = null;
        string? afterOpen = null;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                afterAccepted = await ScanAsync(accepted: true, afterAccepted, cancellationToken);
                afterOpen = await ScanAsync(accepted: false, afterOpen, cancellationToken);
                await Task.Delay(ScanDelay, clock, cancellationToken);
            }
        }
        catch (OperationCanceledException error) when
            (cancellationToken.IsCancellationRequested && error.CancellationToken == cancellationToken) { }
    }

    private async Task<string?> ScanAsync(bool accepted, string? after, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = await journals.CreateScopeAsync();
            var journal = UserTaskJournals.Get(scope);
            var page = await journal.RecoverOwnedAsync(journals.TenantId, accepted, PageSize, after, cancellationToken);
            foreach (var task in page.Items)
            {
                try { await reconciler.ReconcileAsync(journal, task, cancellationToken); }
                catch (Exception error) when (UserTaskJournalProtocol.IsTemporarilyUnavailable(error, cancellationToken))
                {
                    logger.LogDebug("User task {TaskId} remains queued for reconciliation.", task.Id);
                }
            }
            return page.Next;
        }
        catch (Exception error) when (UserTaskJournalProtocol.IsTemporarilyUnavailable(error, cancellationToken))
        {
            logger.LogWarning("User task reconciliation is temporarily unavailable. The journal will retry.");
            return after;
        }
    }
}
