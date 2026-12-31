# OpenID Connect without a client secret

Optional feature `FoundationIdentityExternalOidcTokenFile`. The Elsa host proves itself to the identity provider with a
signed token that its platform writes to a file and replaces before it expires. No secret is stored or rotated in Elsa.
It is made for the workload identity of Kubernetes, such as AKS with Microsoft Entra ID, but works with every provider that
accepts such a token as the `private_key_jwt` client authentication. It uses no Azure library.

## Switching it on

1. Let the provider trust the token. For Entra: add a federated credential to the app registration, with the issuer of the
   cluster, the service account as subject and the audience `api://AzureADTokenExchange`. See
   [Create a trust relationship](https://learn.microsoft.com/en-us/entra/workload-id/workload-identity-federation-create-trust).
2. Give the pod the token. For AKS: enable workload identity and label the pod `azure.workload.identity/use: "true"`. That
   sets `AZURE_FEDERATED_TOKEN_FILE`. See
   [Deploy workload identity](https://learn.microsoft.com/en-us/azure/aks/workload-identity-deploy-cluster).
3. Add the package to the host and enable the feature:

   ```json
   "FoundationIdentityExternalOidcTokenFile": {
     "Authorities": ["https://login.microsoftonline.com/<tenant id>/v2.0"]
   }
   ```

4. Set `clientAuthentication` of the connection to `private_key_jwt` and leave out the client secret.

| Setting | Meaning |
|---|---|
| `Authorities` | Required. The only authorities that may receive the token, exactly as in the connection. Whoever manages connections in Studio chooses the authority of a connection; without this list they could send the token to a server of their own. |
| `TokenFile` | Path of the token. Default: the path in `AZURE_FEDERATED_TOKEN_FILE`. |

The host does not become ready without `Authorities` or a path. A connection is not ready when the file can't be read or its
authority isn't in the list; the log gives the reason.

An app without shells calls
`services.AddFoundationExternalOidcTokenFile(options => options.Authorities = ["https://login.microsoftonline.com/<tenant id>/v2.0"])`.

## Replacing or removing it

Leave the feature out and connections use a client secret or no client authentication, as before. To get the token in
another way, such as a certificate or a key vault that signs, register your own `IOidcClientAssertionSource`
([contract](../Oidc/EXTENSION_POINTS.md)); this package isn't needed then.
