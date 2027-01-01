# Connections Core Extension Points

Connections Core provides the contracts and default services for named,
tenant-owned instances of a connection type that hold non-secret settings plus secret-field
references. Hosts and connector packages replace or extend these seams; core stays free of cloud
vendor types.

## Vocabulary

"Connection" in code and UI is a **service connection** (glossary). It is not a flowchart edge, a
database connection string, or `RuntimeConnectionToken`.

## Registration

Reference the `Elsa.Connections.Core` package and import its root namespace. With logging registered,
call `services.AddElsaConnections()` or pass the application configuration to
`services.AddElsaConnections(configuration)`. Resolve `IConnectionManager` and `IConnectionResolver`
inside a scope. This works without ASP.NET Core, CShells or a database provider.
ASP.NET Core's `AddConnections()` registers HTTP transport services.

Plain DI assumes a trusted host. Provide `IConnectionPermissionGate` for management, testing and
binding on behalf of untrusted callers. Authorize metadata reads and runtime resolution in the
host before calling `FindAsync` or `ResolveAsync`. These operations do not consult that gate.
The [Connections API](../Elsa.Connections/EXTENSION_POINTS.md#api-permissions) registers its own
gate and invokes the operations in `Core/Management/<Operation>/` directly. Replacing
`IConnectionManager` changes the C# facade only.

For secret-backed credentials, call `services.AddSecretsCore(configuration)` from
`Elsa.Secrets.Core.Management` or supply `SecretsOptions` separately. The configuration passed
to `AddElsaConnections` alone does not bind the Secrets encryption or writable-store settings.
Register an authorized scoped [`ISecretCaller`](../../../Secrets/src/Core/EXTENSION_POINTS.md#administration)
for managed writes and binding an existing secret. The [managed credential rules](../../../Secrets/src/Core/EXTENSION_POINTS.md#managed-credentials)
apply even when the host trusts its connection callers.

## Provider selection

For a new type, scheme or credential source, [register the provider](#extend). Replace a registry
before calling `AddElsaConnections()` when the host needs to control which providers are available.
The defaults reject duplicate names or kinds ignoring case.

- `IConnectionTypeRegistry` and `IAuthenticationSchemeRegistry` are singletons. The descriptors
  endpoint lists their providers. Creation and resolution look up those same providers by name.
  Keep `List()` and `Find(name)` consistent so a type or scheme offered to an author is usable.
- `IConnectionCredentialSourceRegistry` selects a source by kind within the current scope.
  A host can restrict which sources are available to that scope. Refuse unknown kinds and apply
  the same policy when checking a cached credential and when resolving its value. Never cache a
  scoped source in a singleton.

## Override

- `IConnectionStore`: persistence of connection definition and state. The default is in-memory;
  [EF persistence](../Persistence/EntityFrameworkCore/README.md) replaces it. `GetCapabilitiesAsync`
  returns the configured metadata provider and its durability; existing contributions default to
  unspecified/non-durable until they explicitly supply `ConnectionStoreCapabilities`.
  Choose durable Secrets storage separately for owned credentials. The writable store defaults
  to `encrypted` and can be selected with `Elsa:Secrets:DefaultWritableStoreName`.
  Derive replacement store tests from `ConnectionStoreContractTests` in `modules/Connections/tests/Tests/`.
  Saves compare both revision and ordinal creation identity atomically. `SaveAsync` increments the
  version on success and throws `ConnectionConflictException` on a mismatch. Pass the revision from
  `ConnectionDocument.GetRevision()` to `TryDeleteAsync` to avoid deleting a later update or replacement.
  Known identities cannot change through save.
  Legacy empty identities can update only equally empty legacy data and remain unknown for retained mapping guards.
- `IConnectionManager` creates, finds and deletes connections. Preserve the documented exceptions
  and compare-and-swap behavior. `CreateConnection` and `UpdateConnection` document the write order.
  Managed replacements compare the secret ID and record revision read before the connection save.
  A concurrent edit conflicts even without an active version. Expiry alone does not change the revision.
- `IConnectionResolver`: point-of-use resolution. Tenant-scoped; owner/run-as is reserved and only
  `tenant` is valid in v1. A connection in `NeedsAuthorization` is refused unless authorization
  begin or callback sets `AllowNeedsAuthorization`. `ConnectionUnavailableException` classifies
  the failure as non-retryable for workflow execution. `IResolvedConnection.Version` identifies
  the metadata revision captured with that resolved settings snapshot. Its compatibility default is zero (unknown); consumers
  requiring revision-bound access must refuse zero rather than separately reading a newer revision.
  `IncarnationId` distinguishes delete/recreate of the same name even when versions repeat. The
  compatibility default is null; new manager-created definitions retain their opaque creation ID
  through saves. `ConnectionMetadata` exposes these same observations. Supplied resolve expectations
  must match that single resolved document; a retained mapping normally supplies only its incarnation
  so later ordinary settings/credential rotation remains effective. Revision-bound clients must require both identities and resolve credentials again
  before use, since a referenced secret can be revoked independently of connection metadata.
- `IConnectionCredentialSource` implementations, keyed by `Kind`: how a connection field's material
  is obtained. Built-ins are `secret` (`ISecretValueResolver`) and `named-credential`
  (`IAccessTokenSource`). Hosts add kinds without changing core. A kind with limits of its own implements `EnsureAllowed`,
  or a token that a scheme stored earlier escapes them.
- `IAccessTokenSource` + `IAccessTokenSourceRegistry`: named credentials declared under
  `Elsa:Credentials:<name>` with a pluggable `Kind`. Kinds of a cloud live in
  extension packages, never in this assembly: [`azure`](../AzureIdentity/README.md) is one.
  The settings of the host limit every kind: `AllowedHosts` (required) lists where the credential may be sent,
  `AllowInsecureHttp` allows plain HTTP, and `Tenants` lists who may use it (all tenants when it is absent).
  A connection that reaches any other host, or belongs to another tenant, is refused when it is saved and when it is used.
  An `oauth2` connection checks the limits again before it uses a stored access token.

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
  than those of the connection must report them in `DestinationsOf`, or the limits of named credentials miss them. A scheme
  that stores such a token calls `IResolvedConnection.DescribeCredential` before each use, and drops the token when the
  source or the request destinations have changed.
- `IHttpRequestAuthenticator`: applies a scheme to an outbound `HttpRequestMessage`. Refuses to
  attach material when the request host is not allowed.
- `IOAuthCallbackHandler`: claims the reserved `/_elsa/connections/oauth/callback` route.
- `IOAuthAuthorizeBeginHandler`: starts an interactive authorization flow for
  `POST /connections/{name}/oauth/authorize`. The first handler that returns a URL wins.

## Known limits of the default operations

- A replaced secret that cannot be deleted after a committed save is reported as a 500 although the update was
  saved; after a conflicted rotation that cleanup failure is logged and not returned, and the replaced secret stays
  Active and unreferenced (#2855 item 2.2).
- The manager cleans up owned secrets before conditionally deleting the metadata. The two stores
  do not share an atomic operation (#2855 item 2.4).
- A failed create rolls back only its own metadata revision. A replacement with a new creation
  identity survives even if it has the same version. Two documents with empty creation identities
  and equal versions remain indistinguishable.
- A create's or update's rollback keeps an owned secret a stored connection still references, but that check only
  protects a commit the next read can see. When a durable store fails with the commit's outcome unknown and the
  commit is not yet visible, the rollback can delete a secret the committed row uses, so the connection fails to
  resolve that credential. Retrying the create or update with the inline value writes the secret again. The
  in-memory store commits visibly or not at all; adding durable metadata does not resolve this limit.

## HTTP type

The built-in `http` connection type supports `api-key` (header or query), `basic`, `bearer`, and
`oauth2`. The `oauth2` scheme is provided by the Integrations OAuth2 connector (#2728); creating an
`http` connection with that scheme requires the connector's `IAuthenticationSchemeProvider` and
`IHttpRequestAuthenticator`. OAuth is not a second HTTP activity.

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
