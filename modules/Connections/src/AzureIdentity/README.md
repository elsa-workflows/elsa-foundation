# Call an API that needs a Microsoft Entra token

This optional package lets a connection sign in as the host: with its managed identity or, on AKS, its workload identity. No secret is stored, and no workflow sees the token.

1. Add the package `Elsa.Connections.AzureIdentity` to the host and enable the feature `AzureNamedCredentials` in the shell. An app that registers its services itself calls `services.AddAzureNamedCredentials()` instead.

2. Give the host its identity through the [standard Azure environment variables](../../../../docs/azure-database-identity.md#give-the-pod-its-identity). Set `AZURE_TOKEN_CREDENTIALS` to `WorkloadIdentityCredential` or `ManagedIdentityCredential`, so that a wrong setup fails at once.

3. Name a credential in the settings of the host, with the scope of the API:

   ```json
   "Elsa": { "Credentials": { "orders-api": { "Kind": "azure", "Scope": "api://orders/.default" } } }
   ```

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

Each request gets a token that is still valid. When Azure gives none, the activity faults with `http.connection.unavailable`, and the log of the host says why.

## Who can use it

Every named credential signs in as the same identity of the host. Choosing one for a connection requires the permission to bind secrets. After that, every workflow in the connection's tenant can use the connection, so give the identity access to only the APIs that workflows may call.

## Use another identity or token issuer

- Another Azure identity: pass any `TokenCredential` to `AddAzureNamedCredentials`.
- Another issuer: register your own `IAccessTokenSource` with its own `Kind`. It needs nothing from this package. See the [extension points of Connections](../Core/EXTENSION_POINTS.md).
