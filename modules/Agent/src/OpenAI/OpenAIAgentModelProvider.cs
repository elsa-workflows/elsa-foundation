using Elsa.Connections.Core;
using Elsa.Connections.Core.Resolution;
using OpenAI;
using Elsa.Agent.Connections;
using Elsa.Persistence.Core.Contracts;
using Microsoft.Extensions.AI;
using OpenAI.Chat;
using System.ClientModel;
using System.ClientModel.Primitives;

namespace Elsa.Agent.OpenAI;

internal sealed class OpenAIAgentModelProvider(IConnectionResolver resolver, IPersistenceAccessContextAccessor access)
    : AgentConnectionModelProvider(resolver, access)
{
    internal const string Key = "openai";
    internal const string ConnectionType = "agent-openai";

    public override string ProviderKey => Key;
    protected override string ConnectionTypeName => ConnectionType;
    protected override bool SupportsPhysicalRequestReservations => true;
    protected override bool SupportsStreaming => true;
    protected override string ProtocolProfile => "openai/2.14.0;chat-completions/v1;meai/10.10.1;http1.1;bearer;retries0;redirects0;stream1";

    protected override IChatClient CreateClient(Uri endpoint, string modelId, SensitiveValue apiKey, HttpClient http) =>
        new StreamedRefusalChatClient(new OpenAIClient(new ApiKeyCredential(apiKey.Reveal()), new OpenAIClientOptions
        {
            Endpoint = new Uri(endpoint, "/v1"),
            Transport = new HttpClientPipelineTransport(http), RetryPolicy = new ClientRetryPolicy(0)
        }).GetChatClient(modelId).AsIChatClient(), static raw => raw is StreamingChatCompletionUpdate { RefusalUpdate.Length: > 0 });
}
