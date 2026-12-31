# Connections Core Extension Points

The Connections core package defines the provider-neutral contracts for service connections: named,
tenant-owned instances of a connection type that hold non-secret settings plus secret-field
references. Hosts and connector packages replace or extend these seams; core stays free of cloud
vendor types.

## Vocabulary

"Connection" in code and UI is a **service connection** (glossary). It is not a flowchart edge, a
database connection string, or `RuntimeConnectionToken`.

## Override

- `IConnectionRepository`: persistence of connection definition and state. The default is in-memory;
  [EF persistence](../Persistence/EntityFrameworkCore/README.md) replaces it. `GetCapabilitiesAsync`
  returns the configured metadata provider and its durability; existing contributions default to
  unspecified/non-durable until they explicitly supply `ConnectionRepositoryCapabilities`.
  Saves compare both revision and ordinal creation identity atomically. Known identities cannot change through save;
  legacy empty identities can update only equally empty legacy data and remain unknown for retained mapping guards.
- `IConnectionManager`: what other modules may do with a connection (create, find, delete).
- `IConnectionResolver`: point-of-use resolution. Tenant-scoped; owner/run-as is reserved and only
  `tenant` is valid in v1. `IResolvedConnection.Version` identifies the metadata revision captured
  with that resolved settings snapshot. Its compatibility default is zero (unknown); consumers
  requiring revision-bound access must refuse zero rather than separately reading a newer revision.
  `IncarnationId` distinguishes delete/recreate of the same name even when versions repeat. The
  compatibility default is null; new manager-created definitions retain their opaque creation ID
  through saves. `ConnectionMetadata` exposes these same observations. Supplied resolve expectations
  must match that single resolved document; a retained mapping normally supplies only its incarnation
  so later ordinary settings/credential rotation remains effective. Revision-bound clients must require both identities and resolve credentials again
  before use, since a referenced secret can be revoked independently of connection metadata.
- `IConnectionCredentialSource` implementations, keyed by `Kind`: how a connection field's material
  is obtained. Built-ins are `secret` (`ISecretValueResolver`) and `named-credential`
  (`IAccessTokenSource`). Hosts add kinds without changing core.
- `IAccessTokenSource` + `IAccessTokenSourceRegistry`: named credentials declared under
  `Elsa:Credentials:<name>` with a pluggable `Kind`. Kinds of a cloud live in
  extension packages, never in this assembly: [`azure`](../AzureIdentity/README.md) is one.
  The settings of the host limit every kind: `AllowedHosts` (required) lists where the credential may be sent,
  `AllowInsecureHttp` allows plain HTTP, and `Tenants` lists who may use it (all tenants when it is absent).
  A connection that reaches any other host, or belongs to another tenant, is refused when it is saved and when it is used.
  These limits don't cover an access token that an `oauth2` connection has already stored: it stays in use after the
  settings change, and someone who manages connections can still send it to another host. Don't use a named credential
  as an OAuth2 client secret in a host whose tenants you don't trust.
- `IConnectionGrantWriter`: compare-and-swap write of OAuth grant material on the expected secret
  version. The distributed lock is an optimization only.

## Extend

- `IConnectionTypeProvider`: a kind of external system (`http`, `google-drive`, …). Must declare
  supported schemes, non-secret settings, an allowed-hosts policy, and `TestAsync`. A type with a URL setting that
  receives the credential must return it from `EndpointsOf`, or it can be moved without `connections:bind-secret`.
  Known implementations include the built-in HTTP contribution (intra-domain) and the stateless
  [Anthropic](../../../Agent/src/Anthropic/README.md) and
  [Azure OpenAI](../../../Agent/src/AzureOpenAI/README.md) agent
  connection types (cross-domain), registered by their optional features through
  `AgentModelConnectionTypeProvider`. The Connections type registry is a singleton immutable
  lookup; contributors must not capture scoped runtime factories/resolvers.
- `IAuthenticationSchemeProvider`: an open auth-scheme plugin (`api-key`, `basic`, `bearer`,
  `oauth2`, …). Core never hard-codes a scheme list. A scheme that sends a credential, or a token it buys, to other hosts
  than those of the connection must report them in `DestinationsOf`, or the limits of named credentials miss them.
- `IHttpRequestAuthenticator`: applies a scheme to an outbound `HttpRequestMessage`. Refuses to
  attach material when the request host is not allowed.
- `IOAuthCallbackHandler`: claims the reserved `/_elsa/connections/oauth/callback` route.
- `IOAuthAuthorizeBeginHandler`: starts an interactive authorization flow for
  `POST /connections/{name}/oauth/authorize`. The first handler that returns a URL wins.

## Safety Rules

- Public metadata models must not expose raw secret or token values.
- Runtime resolution returns secrets only through `ISecretValueResolver` or
  `IConnectionCredentialSource`, wrapped in `SensitiveValue`.
- The workflow connection adapter registers injected token values with
  [`IRuntimeSecretMask`](../../../../engine/src/Runtime/Core/Contracts/IRuntimeSecretMask.cs) for activity fault
  handling. That mask is not a general logger, trace, console, output or persisted-state scrubber.
  Non-workflow consumers must enforce their own diagnostic boundary; using Connections
  does not require coupling their runtime to workflow fault handling.
- `SensitiveValue` has no implicit string conversion; `ToString` returns `[redacted]`; JSON
  serialization throws.
