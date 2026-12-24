# Agent integration: Elsa owns tools, risk, identity and context

This record combines ADRs 0002, 0003, 0021 to 0025 and 0081. ADRs that cite those numbers mean the decisions below.

**The rule.** An agent provider or harness may stream output, propose changes and run long tasks. Elsa's own tools and
review-first proposals are the trust boundary: filesystem, shell, MCP, memory, package, runtime, external-service and
business operations are scoped, permissioned, auditable and reversible where possible. Studio never exposes a
provider's raw capabilities to users, and Studio and authoring code do not depend on a provider SDK's semantics.

## Workflow edits (Weaver)

- **Direct apply changes the designer's working state, not the stored draft.** It is one undoable transaction. The
  designer still owns undo and redo, validation, dirty tracking, save and publish. (was 0002)
- **Elsa classifies risk.** A provider's risk hint is only a hint. The backend classifies each operation batch, Studio
  checks it again against the live working state, and any disagreement or uncertainty falls back to clarification or a
  proposal. (was 0003)

## GitHub Copilot provider

- **No mutation through the SDK's tools.** Mutating actions stay outside Copilot's direct tool surface; proposal
  classification, approval, execution and designer-state validation are Elsa's. (was 0021)
- **One session identity.** The Elsa `AgentSession.Id` is the Copilot session id, so Elsa's durable session state stays
  provider-neutral while Copilot can resume from backend-owned storage. (was 0022)
- **Enabled explicitly.** The feature may be registered without credentials; it reports itself available only when it is
  enabled and its configuration is usable, and Studio reads that through provider-neutral diagnostics. (was 0023)
- **Backend identity only.** Authentication comes from backend configuration, never from Studio-supplied tokens or
  authoring requests. Studio sees only redacted, provider-neutral authentication and configuration diagnostics. Per-user
  identity waits for a provider-neutral credential concept that exposes no SDK-specific secrets. (was 0024)
- **Context is prompt text.** Sanitized context goes in as prompt material, not as SDK attachments or server paths.
  Attachments wait for a provider-neutral contract that exposes no backend path. (was 0025)
