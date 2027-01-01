# Connections Extension Points

The `Elsa.Connections` package provides default services and shell feature registration for service
connections. It depends on `Elsa.Secrets`.

## Service Overrides

Import `Elsa.Connections` and call `services.AddElsaConnections()` for defaults, or
`services.AddElsaConnections(configuration)` to read application settings. ASP.NET Core's
`AddConnections()` registers HTTP transport services and leaves Elsa's services unregistered.

You can replace these services as needed:

- `IConnectionStore` for persistence. The default `InMemoryConnectionStore` drops metadata
  on restart. Opt into [EF persistence](../Persistence/EntityFrameworkCore/README.md) to retain it;
  choose durable Secrets storage separately for owned credentials (`connection:<name>:<field>`),
  which are created in the store named by `Elsa:Secrets:DefaultWritableStoreName` (default `encrypted`).
  `GetCapabilitiesAsync` identifies the actual configured metadata profile; unspecified contributions
  do not claim durability. A replacement must compare both parts of `ConnectionRevision` atomically,
  using ordinal equality for the creation identity. `SaveAsync` increments the version on a match and
  throws `ConnectionConflictException` on a mismatch. For a conditional delete, pass the result of
  `ConnectionDocument.GetRevision()` to `TryDeleteAsync`. It returns false if the document is missing,
  has changed or was replaced. Derive the replacement's tests from `ConnectionStoreContractTests`
  in `modules/Connections/tests/Tests/`.
- `IConnectionManager` for creating, finding and deleting a connection from C# code. A replacement must keep the compare-and-swap
  contract on `IConnectionStore.SaveAsync`, and the exception contract in the `IConnectionManager` XML docs.
  The HTTP endpoints do not go through it: each calls its own operation, next to it in `Management/<Operation>/`.
  The order in which a create and an update write is documented on `CreateConnection` and `UpdateConnection`.
- `IConnectionResolver` for point-of-use resolution. A connection in `NeedsAuthorization` is
  refused unless the request sets `AllowNeedsAuthorization` (authorization begin and callback).
  Callers that need credentials receive `ConnectionUnavailableException`, which implements
  `IRuntimeFaultClassification` so the runtime records it as a non-retryable fault.
- `IAccessTokenSource` implementations, keyed by `Kind`, for named credentials
  (`Elsa:Credentials:<name>`). Cloud-vendor kinds belong in an extension package.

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
- A custom `ISecretAuditSink` that throws after Secrets committed a write makes that write look failed: it is
  reported as not written (500), or as a false 409 when the failure reads as a concurrent change (#3153).
- A secret with no active version (revoked or expired) is rotated without an expected version, and Secrets has
  no guard there, so concurrent updaters are last-writer-wins (#3153).
- A credential version that expires between the update's read and its rotation is reported as a 409 although no
  other request changed it; retrying the update succeeds (#3153).
- `Revoke`, `Delete`, `Test`, `Find` and `List` do not wrap store failures (#3139).

## Extend

- `IConnectionTypeProvider` for a new connection type.
  Known cross-domain contributions: `AgentModelConnectionTypeProvider` configured by
  [AnthropicAgents](../../../Agent/src/Anthropic/README.md),
  [OpenAIAgents](../../../Agent/src/OpenAI/README.md) and
  [AzureOpenAIAgents](../../../Agent/src/AzureOpenAI/README.md).
  They contribute immutable type metadata without capturing a scoped model client factory.
- `IAuthenticationSchemeProvider` for a new auth scheme (OAuth2 plugs in here; see #2728).
- `IHttpRequestAuthenticator` for applying a scheme to `HttpRequestMessage`.
- `IConnectionCredentialSource` for a new credential source kind.

## HTTP type (phase 1)

The built-in `http` connection type supports `api-key` (header or query), `basic`, `bearer`, and
`oauth2`. The `oauth2` scheme is provided by the Integrations OAuth2 connector (#2728); creating an
`http` connection with that scheme requires the connector's `IAuthenticationSchemeProvider` and
`IHttpRequestAuthenticator`. OAuth is not a second HTTP activity.

## OAuth callback

Use `ConnectionsOptions.GetOAuthRedirectUri()` for the URI to register with the provider. It keeps the
deployment path in `PublicBaseUrl`, drops any query or fragment and appends `/_elsa/connections/oauth/callback`.
Configure an absolute HTTP or HTTPS URL with a host and no user information. The API returns HTTP 400
for an invalid base URL and never uses the request host as a fallback.
The [OAuth2 connector](../../../Integrations/src/Connectors/OAuth2/README.md#refresh-ac-5)
checks the connection and updates its grant through Secrets. `HttpConnectionApplication`,
`HttpConnectionRequestOptionKeys` and `HttpConnectionHostGuard` stay internal; authenticators use
`HttpConnectionCredentials`.

## REST API

- `GET/POST /connections` list and create.
- `GET /connections/descriptors` connection types and authentication schemes.
- `POST /connections/picker` Studio picker.
- `GET/PUT/DELETE /connections/{name}` metadata.
- `POST /connections/{name}/revoke` and `/test`.
- `GET /connections/{name}/oauth-redirect-uri` returns the [OAuth redirect URI](#oauth-callback).
- `POST /connections/{name}/oauth/authorize` starts an interactive authorization flow. Tenant-scoped
  and guarded by `connections:manage`. Dispatches to `IOAuthAuthorizeBeginHandler`; unhandled when
  no handler claims the request.
- `GET /_elsa/connections/oauth/callback` (D2). Anonymous. Dispatches to `IOAuthCallbackHandler`;
  unhandled when no handler claims the request.

## API permissions

`connections:manage`, `connections:bind-secret` and `connections:test`, contributed by `ConnectionsPermissionContributor`,
guard administration: create, update, revoke, delete and the OAuth redirect URI need `connections:manage`, binding an
existing secret or a named credential to a field also needs `connections:bind-secret`, and testing needs
`connections:test`.

The list, descriptors, picker and single-connection reads require `workflows/design:read`, which Workflow Design owns
and contributes, or `connections:manage`, because whoever manages connections must see them. The Connections API does
not reference the Workflow Design API, so it names that permission itself; an architecture test compares the name with
the owner's declaration. Binding a connection in a workflow needs no Connections permission: it is authorized by
`workflows/design:manage` on the Workflow Design routes that write drafts or versions, or promote drafts.
