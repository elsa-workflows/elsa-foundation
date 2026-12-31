# Generic OAuth2 connector (#2727)

The Generic OAuth2 connector lives under [`modules/Integrations`](../../modules/Integrations/README.md).
It contributes one authentication scheme (`oauth2`, connections plan D3) for the foundation `http`
connection. It does not add a second HTTP activity and does not ship a `connector.json` activity
catalog ([#2726](https://github.com/elsa-workflows/elsa-foundation/issues/2726) contract rules).

## Acceptance criteria

1. Built against the foundation Connections model and `Elsa.Integrations.Sdk` v1. OAuth2 is one scheme.
2. Authorization-code + PKCE and client-credentials, with configurable auth/token/scopes URLs.
3. BYO client only. Client secret is a connection secret field or a named credential
   (`IAccessTokenSource` / `named-credential`).
4. Callback at `/_elsa/connections/oauth/callback`, built from `PublicBaseUrl`.
   Authorization-code flow starts at `POST /connections/{name}/oauth/authorize`.
5. Refresh on 401 or expiry writes the grant with compare-and-swap on the secret version; a lost
   race re-reads and uses the winner and never overwrites it. Grants and PKCE secrets are created in
   the store named by `Elsa:Secrets:DefaultWritableStoreName` (default `encrypted`). That store must
   be registered and writable. A host-provided store is selected by that name, not by reusing
   `encrypted`.
   A refresh that omits `refresh_token` keeps the existing one. A refresh that omits `expires_in`
   stores no expiry.
6. A connector activity applies the foundation `http` connection through `IHttpConnectionApplicator`.
   `SendHttpRequest` doesn't support this scheme: it sends its request from a background job, which accepts only
   schemes without refreshable state, such as `api-key`, `basic` and `bearer`. A run with an `oauth2` connection faults with
   `http.connection.unavailable`, although saving, publishing and testing the connection succeed.
   For an API that needs a Microsoft Entra token, use a `bearer` connection with a
   [named credential of the host's identity](../../modules/Connections/src/AzureIdentity/README.md).
   The Authorization header is `Bearer` unless `tokenHeaderScheme` overrides it. An authorization-code
   connection stays `NeedsAuthorization` until the callback writes a grant, then `Ready`. Permanent
   grant loss (`invalid_grant`, a missing grant, one issued for other settings, or a 401 with no refresh token) returns it to
   `NeedsAuthorization` and faults with `ConnectionUnavailableException`. Transient token-endpoint
   failures (5xx or network errors) leave status unchanged.
7. Access and refresh tokens resolve through `ISecretValueResolver` and are registered with
   `IRuntimeSecretMask`, which the host masks the activity's recorded fault text with; results, warnings and log lines
   the activity writes are not masked.
8. Harness tests against a mock OAuth server; live lab test pending.
9. Signing/scan stub until valence-works/elsa-control#802.

## Blockers

Hosted connections platform (valence-works/elsa-control#801) has not landed.
