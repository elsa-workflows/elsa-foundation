# Generic OAuth2 connector

Elsa Integrations OAuth2 **authentication scheme** for the Elsa Connector Builder.
Tracked by [#2727](https://github.com/elsa-workflows/elsa-foundation/issues/2727).

This package is not a second HTTP activity and does not carry a `connector.json` activity
catalog. Connector activities use it through the foundation `http` connection. `SendHttpRequest`
refuses it when it runs, because its background job accepts no scheme with refreshable state. The scheme
registers as `IAuthenticationSchemeProvider` and `IHttpRequestAuthenticator`.

## Scheme (D3)

`oauth2` is one plug-in authentication scheme:

- `authorization_code` with PKCE S256
- `client_credentials`
- Configurable `authorizationUrl`, `tokenUrl`, `scopesUrl`, and `scopes`
- BYO client id (setting) and client secret (connection secret field or named credential). The `AllowedHosts` of a
  named credential must list the host of `tokenUrl`, which gets the client secret, and the hosts of
  the API, which get the access token. The limits are checked again before a stored access token is used

Grants and PKCE secrets are created in the store named by `Elsa:Secrets:DefaultWritableStoreName`
(default `encrypted`). Select a registered, writable store with `ISecretStore.IsRecordBacked`.
The conditional write assumes that discarding a record also discards its payload.

## Callback (D2)

The provider redirects to `/_elsa/connections/oauth/callback`, built from `PublicBaseUrl`.
This package claims that reserved route through `IOAuthCallbackHandler`.
`POST /connections/{name}/oauth/authorize` starts the authorization-code flow through
`IOAuthAuthorizeBeginHandler`. Starting the flow authorizes one destination and cleanup of its
temporary verifier. The public return consumes the verifier before contacting the provider. The
approval expires after ten minutes. Restart the flow after a failed or cancelled exchange.

## What a stored grant is good for

A grant records what it was issued for: the grant type, client id, `tokenUrl`, `scopes`, the secret or named credential
that supplies the client secret, and everywhere the access token may go. When one of these changes, the grant
is not used. Client-credentials connections get a new one, and authorization-code connections need authorization again.
Rotating the client secret keeps the grant.

Deleting the connection deletes its grant. No connection can use a grant as its own credential.

## Refresh (AC 5)

The connector registers `oauth2-grant` as its runtime field. A workflow can use that field without
an interactive identity. The connector checks the tenant, connection identity, owner, settings and
revocation around the provider call. The browser return also requires the revision that began sign-in.
During a runtime refresh, a display name or status update can advance that revision. The grant write
still requires the secret identity and version read with its value. A slower worker can use a newer,
usable grant even when the provider rejected the old refresh token. A conflict while recording
`Ready` retries only the connection update, without repeating the provider call.

Hosts can select a Secrets implementation through `UseSecretOperations`. Preserve the conditional
create and rotate behavior, including the owner and secret identity checks. The provider call,
grant write and connection update are separate operations.
A 401 (or expiry) with no refresh token faults for authorization-code connections: the
connection needs authorization again. Client-credentials connections acquire a new grant.

The Authorization header uses `Bearer` (RFC 6750) when `token_type` is missing, `bearer` in
any casing, or any non-standard value such as Slack's `bot`. Set `tokenHeaderScheme` to send
a different scheme. The grant still stores the raw `token_type`.

## Secrets (AC 7)

Access and refresh tokens are resolved through foundation `ISecretValueResolver` and
registered with `IRuntimeSecretMask`. What the host masks with it is the activity's recorded fault text; a result, warning
or log line the activity writes with a token is its own to keep clean.

## SDK

Duende.IdentityModel builds the authorization URL and handles the authorization code,
client credentials and refresh token exchanges. Elsa supplies its dedicated token HTTP
client, sends client credentials in the form body and owns the PKCE verifier, callback
state and stored grant.

This package references `Elsa.Integrations.Sdk` and `AddOAuth2Connector` calls
`AddElsaIntegrationsRuntime`. Service connections stay on `Elsa.Connections`.

## Tests

`Elsa.Integrations.Connectors.OAuth2.Tests` applies the connection to requests against an in-process mock
OAuth server. A live-provider run on the lab shard is pending. Packages are not signed or scanned yet, see
[valence-works/elsa-control#802](https://github.com/valence-works/elsa-control/issues/802).
