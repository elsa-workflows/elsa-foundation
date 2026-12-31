using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Elsa.Agent.Connections;

/// <summary>Reports a refusal in a streamed answer as filtered content.</summary>
/// <param name="isRefusal">Recognizes a refusal in the SDK's own update. While streaming, the OpenAI binding doesn't report a refusal in text otherwise.</param>
internal sealed class StreamedRefusalChatClient(IChatClient inner, Func<object?, bool> isRefusal) : DelegatingChatClient(inner)
{
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken).WithCancellation(cancellationToken))
        {
            if (isRefusal(update.RawRepresentation)) update.FinishReason = ChatFinishReason.ContentFilter;
            yield return update;
        }
    }
}
