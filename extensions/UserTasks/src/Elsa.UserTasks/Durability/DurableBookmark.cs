extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Serialization.Core;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.UserTasks.Durability;

// In-memory projection only. The activity keeps its own versioned checkpoint and fault codes.
internal readonly record struct BookmarkState<T>(string Id, T Request, bool Opened = false,
    string? CompletionId = null, bool Retry = false);

internal enum JournalAction { None, Complete, Cancel, Acknowledge }

internal sealed class DurableBookmark<TRequest, TSignal, TResponse>(
    DurableOperation<TRequest, bool> open,
    DurableOperation<TSignal, TResponse?> resolve,
    string closeName, TimeSpan retryDelay, TimeSpan keepFor,
    Func<string, string> key, Func<string, string?, TSignal> signal,
    Func<TSignal, string, string?> readCompletionId, Func<TResponse, string, string, bool> matches)
    where TRequest : class where TSignal : class where TResponse : class
{
    internal Contracts.Wait Open(TRequest request) => open.Schedule(request, opensTrackedWait: true);

    private JsonElement Signal(string id, string? completionId) =>
        JsonSerializer.SerializeToElement(signal(id, completionId), JsonBaseline.Options);

    internal Contracts.ActivityTransition Cancel(string id) =>
        new Contracts.ActivityTransition(Contracts.ActivityTransitionKind.Complete)
            .With(Contracts.Effect.Work(closeName, Signal(id, null)));

    internal Contracts.ActivityTransition Resume(BookmarkState<TRequest> state, JsonElement? payload,
        Func<BookmarkState<TRequest>, Contracts.Wait, Contracts.ActivityTransition> suspend,
        Func<TResponse, Contracts.ActivityTransition> complete,
        Func<Contracts.ActivityTransition> openRefused, Func<Contracts.ActivityTransition> invalidResponse)
    {
        if (state.Retry)
            return suspend(state with { Retry = false }, state.CompletionId is null
                ? Open(state.Request) : resolve.Schedule(signal(state.Id, state.CompletionId)));

        if (state.CompletionId is { } expected)
        {
            var result = resolve.Read(payload);
            if (result is { Retry: true })
                return suspend(state with { Retry = true }, Contracts.Wait.For(retryDelay));
            return result?.Value is { } answer && matches(answer, state.Id, expected)
                ? complete(answer) : invalidResponse();
        }

        if (state.Opened)
        {
            var notice = payload?.Deserialize<TSignal>(JsonBaseline.Options);
            if (notice is null || readCompletionId(notice, state.Id) is not { Length: > 0 } id)
                return invalidResponse();
            return suspend(state with { CompletionId = id }, resolve.Schedule(signal(state.Id, id)));
        }

        // Reopen directly. A delay here would drop the tracked opening handle.
        var opened = open.Read(payload);
        if (opened is { Retry: true }) return suspend(state, Open(state.Request));
        return opened is { Value: true }
            ? suspend(state with { Opened = true }, Contracts.Wait.On(key(state.Id))) : openRefused();
    }

    // Only the journal can commit the resulting transition. A later scan of that committed
    // completion may release the exact receipt, even if the workflow has already ended.
    internal async ValueTask<JournalAction> ReconcileAsync(Contracts.IWorkflowWaits waits, Contracts.IWorkflowEvents events,
        string runId, string waitId, string id, string? completionId, bool completed, CancellationToken token)
    {
        var status = await waits.FindAsync(runId, waitId, token);
        if (completed)
        {
            if (completionId is null) return JournalAction.None;
            if (status.State == Contracts.WaitState.Resumed && status.EventId == completionId)
            {
                await waits.AcknowledgeAsync(runId, waitId, completionId, token);
                status = await waits.FindAsync(runId, waitId, token);
            }
            return status.State == Contracts.WaitState.Gone ? JournalAction.Acknowledge : JournalAction.None;
        }

        // Whole-run termination can remove a wait without calling the activity's cancellation hook.
        if (status.State == Contracts.WaitState.Gone) return JournalAction.Cancel;
        if (completionId is null) return JournalAction.None;
        if (status.State == Contracts.WaitState.Resumed && status.EventId == completionId)
            return JournalAction.Complete;
        if (status.State == Contracts.WaitState.Live)
            await events.PublishAsync(key(id), Signal(id, completionId), new(completionId, KeepFor: keepFor), token);
        return JournalAction.None;
    }
}
