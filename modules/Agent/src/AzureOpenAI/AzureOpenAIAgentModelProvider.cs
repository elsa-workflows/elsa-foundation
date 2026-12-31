using Azure.AI.OpenAI;
using Elsa.Agent.Connections;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Resolution;
using Elsa.Persistence.Core.Contracts;
using Microsoft.Extensions.AI;
using OpenAI.Chat;
using System.ClientModel;
using System.ClientModel.Primitives;

namespace Elsa.Agent.AzureOpenAI;

internal sealed class AzureOpenAIAgentModelProvider(IConnectionResolver resolver, IPersistenceAccessContextAccessor access)
    : AgentConnectionModelProvider(resolver, access)
{
    internal const string Key = "azure-openai";
    internal const string ConnectionType = "agent-azure-openai";

    public override string ProviderKey => Key;
    protected override string ConnectionTypeName => ConnectionType;
    protected override bool SupportsPhysicalRequestReservations => true;
    protected override bool SupportsStreaming => true;
    protected override string ProtocolProfile => "azure-openai/2.1.0;api/2024-10-21;openai/2.14.0;meai/10.10.1;http1.1;api-key;retries0;redirects0;stream1";

    protected override IChatClient CreateClient(Uri endpoint, string modelId, SensitiveValue apiKey, HttpClient http) =>
        new StreamedRefusalChatClient(new AzureOpenAIClient(endpoint, new ApiKeyCredential(apiKey.Reveal()), new AzureOpenAIClientOptions(AzureOpenAIClientOptions.ServiceVersion.V2024_10_21)
        {
            Transport = new HttpClientPipelineTransport(http), RetryPolicy = new ClientRetryPolicy(0)
        }).GetChatClient(modelId).AsIChatClient(), static raw => raw is StreamingChatCompletionUpdate { RefusalUpdate.Length: > 0 });
}
