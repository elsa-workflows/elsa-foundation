# Dashboard authoring with the assistant

`StudioDashboardAssistant` contributes one provider-independent authoring implementation over the existing assistant engine. The shell explicitly depends on `AssistantApi` for its advertised bootstrap/session HTTP transport. The host composes `StudioDashboardApi`, its native query owners and durable resource store, canonical `IDashboardActorContext`, the generic assistant services and one configured assistant provider. The existing [Copilot adapter](../GitHubCopilot/README.md) owns its options and configuration. This module has no provider SDK or credential retrieval code.

The installed context source admits one versioned native question draft and current authorized dataset declarations. It checks the authentication subject against the conversation owner separately from the canonical user used for resource ACLs and query scopes. Saved resources require current read access, disclosed definitions and the exact saved revision. New draft authoring requires current question read and create rights; saved authoring requires the resource's current edit capability.

The three read-only tools discover declarations, propose a validated declarative question, or ask a bounded clarification. Preparations and retained evidence are revalidated against current source support, resource access and the originating resource, editor generation and working revision. Context, guidance, tool arguments and proposals have explicit byte bounds. Oversized discovery requires selecting one dataset in the ordinary editor.

Tool results contain definitions and declarations. They contain no native query result rows or aggregate values. The native authoring facade runs preview as the current canonical viewer after the generic engine returns an authorized proposal; the result is returned only to the native caller. Studio's generic assistant result renderer separately uses the native preview API. Neither path writes, shares or publishes a saved resource. Use and Save remain explicit native actions.

The [backend tests](../../tests/Dashboard/Tests/DashboardAssistantTests.cs) run the registered generic collector, registry, tool invoker, session store and turn engine with the native query service and a migrated owned SQLite resource store. Only the model, installed data source, identity and host authorization boundaries are deterministic fixtures. These tests establish backend contract behavior and data-disclosure boundaries; they are not live-model or composed Studio UX acceptance.

## Embedding

A host can use the assistant to prepare and preview a question without a web server. Import `Elsa.AI.Core`, `Elsa.AI.Dashboard` and `Elsa.Studio.Dashboard.Core`. The host supplies logging, a host environment, inline events, a trusted Dashboard actor, a store, source contributors and an assistant provider.

```csharp
services.AddAssistantCore();
services.AddDashboardManagement();
services.AddDashboardAuthoring();
services.ValidateDashboardAuthoring();
```

Supply an `IAssistantToolAuthorizer` to allow tools under the host's policy. The assistant default denies tool use. The [Dashboard services](../../../Dashboard/src/README.md#embedding-without-a-shell) still enforce current access and definition validation. Call `UseDashboardAuthoringService<T>()` once before or after adding the default to select another scoped implementation. Validate after all registrations. Validation checks the Dashboard contracts without constructing a service.

The `StudioDashboardAssistant` shell feature calls the same registration and adds the bootstrap and session links. Plain DI advertises no HTTP routes.

## Cross-domain contributions

`AddDashboardAuthoring()` registers `DashboardAuthoringContextProvider` through `TryAddEnumerable<IAssistantContextProvider>` for the generic `AssistantContextCollecting` / `CollectAssistantContext` fan-in. It admits Dashboard-owned declarations/drafts and re-admits retained evidence under current native authority.

`DashboardDatasetTool`, `DashboardQuestionTool` and `DashboardClarificationTool` register through `TryAddEnumerable<IAssistantTool>` for `AssistantToolsCollecting` / `CollectAssistantTools`. Their common `DashboardAuthoringTool` also implements `IAssistantToolAuthorization`; the existing invoker/executor calls that companion with current host policy, with no second authorization registry. The [canonical assistant catalog](../Core/EXTENSION_POINTS.md) owns the public signatures, lifetimes and event payload/publication contracts. `DashboardAssistantCapabilityProvider` advertises the matching `dashboards.authoring` build capability through the existing `AssistantCapabilitiesCollecting` / `CollectAssistantCapabilities` fan-in. Its declared permission is independently enforced during current-authority context/tool admission; bootstrap discovery grants no authority. Dashboard adds no aggregator or model orchestration loop. See the [owning catalog](EXTENSION_POINTS.md).

The owning Studio Dashboard module registers context/prompts/result renderers with the public Studio SDK; its native editor owns explicit Use/Undo/Save and current binding. Actual previews stay outside provider transcripts. Generic Core, host and Copilot adapter contain no Dashboard dataset branches.
