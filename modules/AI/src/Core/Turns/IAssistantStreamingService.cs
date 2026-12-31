
namespace Elsa.AI.Core.Turns;

public interface IAssistantStreamingService
{
    /// <summary>Streams a turn only after complete disclosure provenance has been retained and authorized.</summary>
    /// <exception cref="Contributions.AssistantContributionException">An installed contribution or disclosure infrastructure boundary failed.
    /// The exception localizes the session/operation and retains the original cause; transport callers choose logging and redacted presentation.</exception>
    IAsyncEnumerable<AssistantStreamEvent> StreamAsync(string sessionId, CancellationToken cancellationToken = default);
}
