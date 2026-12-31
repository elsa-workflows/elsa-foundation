using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Elsa.Agent.AzureOpenAI;

/// <summary>Reports a refusal in a streamed answer as filtered content.</summary>
internal sealed class AzureOpenAIChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken).WithCancellation(cancellationToken))
        {
            // This binding exposes streaming refusal only on the raw SDK update, unlike its
            // atomic ErrorContent mapping. Surface the refusal before stripping provider data.
            if (update.RawRepresentation is global::OpenAI.Chat.StreamingChatCompletionUpdate raw && !string.IsNullOrEmpty(raw.RefusalUpdate))
                update.FinishReason = ChatFinishReason.ContentFilter;
            yield return update;
        }
    }
}
