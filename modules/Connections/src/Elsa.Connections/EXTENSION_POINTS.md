# Connections Extension Points

The `Elsa.Connections` package exposes two optional shell features. `Connections` depends on the
`Secrets` feature and registers the [Core defaults](../Core/EXTENSION_POINTS.md#registration).
`ConnectionsApi` adds HTTP endpoints and checks permissions against the current principal.
Applications that only need the manager or resolver can reference `Elsa.Connections.Core` directly.

## OAuth callback

Use `GetOAuthRedirectUri()` on `Elsa.Connections.Core.ConnectionsOptions` for the provider URI. It keeps the
deployment path in `PublicBaseUrl`, drops any query or fragment and appends `/_elsa/connections/oauth/callback`.
Configure an absolute HTTP or HTTPS URL with a host and no user information. The API returns HTTP 400
for an invalid base URL and never uses the request host as a fallback.
The [OAuth2 connector](../../../Integrations/src/Connectors/OAuth2/README.md#refresh-ac-5)
checks the connection and updates its grant through Secrets. `HttpConnectionApplication`,
`HttpConnectionRequestOptionKeys` and `HttpConnectionHostGuard` stay internal; authenticators use
`Elsa.Connections.Core.Http.HttpConnectionCredentials`.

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
