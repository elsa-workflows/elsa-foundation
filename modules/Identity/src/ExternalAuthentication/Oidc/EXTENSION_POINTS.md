# Managed OpenID Connect contracts

| Contract | Kind | Consumer and invariant |
|---|---|---|
| `IOidcClientAssertionSource` | Replacement | Supplies the signed token for connections with `clientAuthentication` `private_key_jwt`, for every check and code exchange. No default: without one such a connection isn't ready. [TokenFile](../OidcTokenFile/README.md) is an optional implementation that reads the token of the platform from a file. An implementation returns a token only for an authority that the host trusts, because whoever manages connections chooses the authority. |
