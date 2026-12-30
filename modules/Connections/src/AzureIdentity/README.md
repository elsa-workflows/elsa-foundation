# Call an API that needs a Microsoft Entra token

This optional package lets a connection sign in as the host: with its managed identity or, on AKS, its workload identity. No secret is stored, and no workflow sees the token.

1. Add the package `Elsa.Connections.AzureIdentity` to the host and enable the feature `AzureNamedCredentials` in the shell. The shell also needs `HttpConnections` for `SendHttpRequest`, and `ConnectionsApi` to create the connection. An app that registers its services itself calls `services.AddAzureNamedCredentials()` instead.

2. Give the host its identity through the [standard Azure environment variables](../../../../docs/azure-database-identity.md#give-the-pod-its-identity). Set `AZURE_TOKEN_CREDENTIALS` to `WorkloadIdentityCredential` or `ManagedIdentityCredential`, so that a wrong setup fails at once.

3. Name a credential in the settings of the host, with the scope of the API and the hosts that may receive its token:

   ```json
   "Elsa": {
     "Credentials": {
       "orders-api": {
         "Kind": "azure",
         "Scope": "api://orders/.default",
         "AllowedHosts": ["orders.example"]
       }
     }
   }
   ```

   `AllowedHosts` takes host names without a port (international names in punycode), and `*.orders.example` for every host below one. A listed host is allowed on every port and path. A credential without this list is refused. Add `"Tenants": ["tenant-a"]` to keep it from all other tenants.

4. Create a connection with that credential through the API (`POST /connections`). Studio has no field for a named credential yet.

   ```json
   {
     "name": "orders",
     "typeName": "http",
     "authScheme": "bearer",
     "settings": { "baseUrl": "https://orders.example" },
     "secretFields": { "token": { "sourceKind": "named-credential", "namedCredentialName": "orders-api" } }
   }
   ```

5. Select the connection `orders` in `SendHttpRequest`, in Studio or in code.

Each request gets a token that is still valid.

## When no token arrives

- The activity faults with `http.connection.unavailable`, and the log of the host names the credential and the reason: Azure refused the sign-in, the credential has no `Scope`, its settings no longer allow the connection, or no package provides its `Kind`.
- The activity takes its `Timeout` outcome: Azure did not answer within the time limit of the request.

## Who can use it

Every credential of kind `azure` signs in as the same identity of the host, for all tenants. Choosing one for a connection requires the permission `connections:bind-secret`.

- Whoever holds that permission chooses the hosts of the connection, but only from `AllowedHosts`. A connection that reaches any other host is refused, when it is saved and when it is used. The token never follows a redirect to another server.
- Every workflow in the connection's tenant can use the connection. Give the identity access to only the APIs that workflows may call.

## Use another identity or token issuer

- Another Azure identity: call `AddAzureNamedCredentials` with your own `TokenCredential` on the services of the host. It takes precedence over the feature.
- Another issuer: register your own `IAccessTokenSource` with its own `Kind`. It needs nothing from this package. See the [extension points of Connections](../Core/EXTENSION_POINTS.md).
