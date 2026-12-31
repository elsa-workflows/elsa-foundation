using Elsa.AI.Core.Contributions;

namespace Elsa.AI.Core.Turns;

/// <summary>One foreground feature boundary; delegates include synchronous custom failures.</summary>
internal sealed class AssistantTurnBoundary(string sessionId)
{
    private readonly object gate = new();
    internal string SessionId = sessionId;
    internal AssistantContributionException? Failure { get; private set; }
    internal AssistantContributionException? CallbackFailure { get; private set; }

    internal AssistantContributionException Capture(string operation, Exception cause)
    {
        var domain = cause as AssistantContributionException ?? new AssistantContributionException(
            $"Assistant disclosure '{operation}' for session '{SessionId}' could not complete.", cause);
        lock (gate)
        {
            if (Failure is null) Failure = domain;
            else if (!Contains(Failure, domain))
                Failure = Contains(domain, Failure) ? domain : new AssistantContributionException(
                    $"Assistant disclosure '{operation}' for session '{SessionId}' encountered multiple failures.",
                    new AggregateException("Assistant disclosure retained multiple causal failures.", Failure, domain));
            return Failure;
        }
    }

    internal void FailCallback(AssistantContributionException failure)
    {
        lock (gate) CallbackFailure = Capture("provider-callback", failure);
    }

    private static bool Contains(Exception parent, Exception value)
        => ReferenceEquals(parent, value) || (parent is AggregateException aggregate
            ? aggregate.InnerExceptions.Any(inner => Contains(inner, value))
            : parent.InnerException is { } inner && Contains(inner, value));

    internal async Task<T> CallAsync<T>(string operation, Func<Task<T>> action, CancellationToken token = default)
    {
        try { return await action(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception cause) { throw Capture(operation, cause); }
    }

    internal async Task CallAsync(string operation, Func<Task> action, CancellationToken token = default)
    {
        try { await action(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception cause) { throw Capture(operation, cause); }
    }

    internal T Call<T>(string operation, Func<T> action, CancellationToken token = default)
    {
        try { return action(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception cause) { throw Capture(operation, cause); }
    }
}
