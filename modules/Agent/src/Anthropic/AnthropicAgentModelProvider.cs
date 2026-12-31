using Anthropic;
using Elsa.Agent.Connections;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Resolution;
using Elsa.Persistence.Core.Contracts;
using Microsoft.Extensions.AI;

namespace Elsa.Agent.Anthropic;

internal sealed class AnthropicAgentModelProvider(IConnectionResolver resolver, IPersistenceAccessContextAccessor access)
    : AgentConnectionModelProvider(resolver, access)
{
    internal const string Key = "anthropic";
    internal const string ConnectionType = "agent-anthropic";

    public override string ProviderKey => Key;
    protected override string ConnectionTypeName => ConnectionType;
    protected override bool SupportsPhysicalRequestReservations => true;
    protected override bool SupportsStreaming => true;
    protected override string ProtocolProfile => "anthropic/12.32.0;messages/2023-06-01;meai/10.10.1;http1.1;api-key;retries0;redirects0;stream1";

    protected override IChatClient CreateClient(Uri endpoint, string modelId, SensitiveValue apiKey, HttpClient http) =>
        new AnthropicChatClient(new AnthropicClient(new global::Anthropic.Core.ClientOptions
        {
            ApiKey = apiKey.Reveal(), AuthToken = null, BaseUrl = endpoint.AbsoluteUri.TrimEnd('/'), HttpClient = http, MaxRetries = 0
        }).AsIChatClient(modelId));
}
