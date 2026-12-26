# OpenAI agents

Enable `OpenAIAgents` to add the `openai` agent model owner and
`agent-openai` connection type. This uses a direct OpenAI project API key, independently of
Azure OpenAI and the assistant. See the [shared connection guide](../Connections/README.md) for
secret ownership, capability declarations, model settings, schema limits and request controls.

For a GPT-4.1 mini example, use endpoint `https://api.openai.com`, allowed host `api.openai.com`,
model `gpt-4.1-mini`, output ceiling `32768`, structured results `true`, temperature supported `true`,
authentication `api-key` and secret field `apiKey`. The factory appends `/v1` internally. The official
OpenAI SDK sends Bearer authentication to Chat Completions with SDK retries disabled. Capability
declarations are explicit configuration; the connection test does not make an inference request.

Model access, billing and real inference need separate live verification.

[OpenAI model documentation](https://developers.openai.com/api/docs/models/gpt-4.1-mini).

Follow the [Studio example](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/1179-agents/openai-provider/quickstart.md) to author a typed copywriter. There is no agent runtime yet, so publication is refused.

## Cross-domain contributions

- `IConnectionTypeProvider` (Connections Core): registers the stateless `agent-openai`
  connection-type contribution without capturing a scoped model factory or resolver.
- `IAgentModelCapabilitiesSource` and `IAgentModelClientFactory` are intra-domain Agent
  contributions for the exact `openai` key, registered scoped; their canonical ports are in
  [Agent Core](../Core/EXTENSION_POINTS.md).
