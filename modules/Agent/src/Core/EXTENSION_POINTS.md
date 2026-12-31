# Agent model contributions

Owner contract package: `Elsa.Agent.Core`. Elsa 4.0 has no agent runtime ([ADR 0099](../../../../docs/adr/0099-clean-slate-execution-kernel.md),
#3519): an agent can be authored, but publishing it is refused. Authoring uses the capability port below; the client port has
no caller until a runtime exists.

## Model providers

[`IAgentModelCapabilitiesSource`](ModelClients/IAgentModelCapabilitiesSource.cs) owns authoring
metadata; [`IAgentModelClientFactory`](ModelClients/IAgentModelClientFactory.cs) owns runtime
client creation. Register scoped implementations through DI, keyed by their exact `ProviderKey`. Each
operation requires exactly one matching owner of its own port; duplicates and missing owners are refusals.
A provider can implement both ports, while authoring-only and runtime-only hosts register only what they consume.
This registry is independent of the assistant's selected assistant provider.
Known intra-domain contributions are `AnthropicAgentModelProvider`, `OpenAIAgentModelProvider` and
`AzureOpenAIAgentModelProvider`, registered scoped by their respective optional agent features.

`GetCapabilitiesAsync` reads authorized current model metadata without inference. The capabilities
fingerprint identifies the effective settings/schema/token support. The supplied settings schema must
use the [bounded JSON profile](../JsonSchema/README.md); unsupported or invalid settings refuse
publication. Treat unsupported or unknown structured-result support as unavailable.
`SupportsResultSchemaAsync` admits the actual expanded result schema before publication. Its compatibility
default preserves the original declaration of support for the bounded profile; contributors with narrower
SDK support override it. A false result refuses publication even when general JSON support is true.

`OpenAsync` resolves the logical operational connection at point of use, checks current access and
revocation against the supplied native provenance, and returns an owned transient client lease. The
identity is provenance for verification, not a caller-provided authorization grant. Credentials and
SDK objects never enter the descriptor. The lease's capability fingerprint must
match publication and its connection version must be positive. The caller owns model selection,
response schema, maximum output tokens and tool admission.

A caller supplies `AgentModelOpenRequest.DispatchAuthority`, a per-invocation callback rather than a DI contribution or
serialized descriptor field. A qualified client calls `BeforeSendAsync` below its SDK before every physical model request,
and sets the lease's `EnforcesDispatchAuthority` only when that mechanism is installed. No callback grants access to a
connection.

A lease's `SupportsStreaming` defaults to false. Set it only after qualifying the client's actual streaming terminal and
refusal signals. Include changed effective support in the model profile fingerprint; never claim qualification from the
presence of an SDK method.

The [connection-backed contributors](../Connections/README.md) add separate Anthropic, OpenAI and Azure OpenAI
profiles.
