using System.Runtime.CompilerServices;
using Elsa.AI.Core.Turns;

namespace Elsa.AI.GitHubCopilot;

/// <summary>Reports every failure of an SDK turn as one redacted error event.</summary>
internal static class GitHubCopilotTurnGuard
{
    // Own the complete iterator lifetime: construction and async cleanup may fail as well as
    // MoveNext. Never let an SDK exception (including its inner chain) escape to generic logging.
    public static async IAsyncEnumerable<AssistantStreamEvent> RunAsync(IAsyncEnumerable<AssistantStreamEvent> turn, GitHubCopilotErrors errors,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        IAsyncEnumerator<AssistantStreamEvent>? iterator = null;
        AssistantStreamEvent? failure = null;
        AssistantStreamEvent? completion = null;
        try
        {
            try { iterator = turn.GetAsyncEnumerator(cancellationToken); }
            catch (Exception error)
            {
                cancellationToken.ThrowIfCancellationRequested();
                failure = errors.TurnFailed(error);
            }

            while (iterator is not null && failure is null)
            {
                var moved = false;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    moved = await iterator.MoveNextAsync();
                    cancellationToken.ThrowIfCancellationRequested();
                }
                catch (Exception error)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    failure = errors.TurnFailed(error);
                }
                if (failure is not null || !moved) break;
                // A clean SDK completion is not established until owned session/client cleanup
                // has finished. A cleanup fault must not be reported after a successful terminal.
                if (iterator.Current.Kind == AssistantStreamEventKind.Completed) completion = iterator.Current;
                else yield return iterator.Current;
            }
        }
        finally
        {
            if (iterator is not null)
            {
                try { await iterator.DisposeAsync(); }
                catch (Exception error) { failure ??= errors.TurnFailed(error); }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (failure is not null) yield return failure;
        else if (completion is not null) yield return completion;
    }
}
