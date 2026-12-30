# Sign in to an Azure database without a password

A host can sign in to Azure Database for PostgreSQL and to Azure SQL with a managed identity or, on AKS, a workload identity. The connection string then holds no secret. This covers every Elsa store, the workflow engine, the database locks, and the host's own stores: cluster membership, Data Protection keys and sign-in tokens.

Signing in is all that this replaces. The keys that sign tokens and encrypt stored secrets are still settings of the host.

## Give the pod its identity

On AKS, [workload identity](https://learn.microsoft.com/azure/aks/workload-identity-overview) puts the identity in the pod's environment: `AZURE_CLIENT_ID`, `AZURE_TENANT_ID` and `AZURE_FEDERATED_TOKEN_FILE`. For a user-assigned managed identity elsewhere, set `AZURE_CLIENT_ID` to its client id.

Use two identities, each with its own Kubernetes service account:

| Identity | Used by | May do |
|---|---|---|
| `elsa-migrator` | The job that applies migrations | Create and change tables |
| `elsa-app` | The hosts, with the [`Validate` policy](../foundation/Persistence/src/EntityFrameworkCore/README.md#choosing-the-policy-operator-setting) | Read and write rows |

## Add it to your host

Elsa's hosts and images don't contain the Azure libraries. The package `Elsa.Persistence.AzureIdentity` adds them.

### In your own app or host

Reference the package. For Azure SQL that is all. For PostgreSQL, also register it:

```csharp
builder.Services.AddAzureDatabaseIdentity();
```

### In your own image

The host's own stores sign in with it too, and the host registers their services before it loads any feature package. So this package can't come from a package feed. Add it to an image [on the Foundation base image](../docker/profiles/README.md#build-your-own-image-on-the-foundation-base-image) with a small project that .NET loads [at start](https://learn.microsoft.com/aspnet/core/fundamentals/host/platform-specific-configuration). `AzureSignIn.csproj` names the package in the version that the image's `package-versions.json` lists:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
    <PackageReference Include="Elsa.Persistence.AzureIdentity" Version="[<version>]" />
  </ItemGroup>
</Project>
```

`AzureSignIn.cs`:

```csharp
using Elsa.Persistence.AzureIdentity;
using Microsoft.AspNetCore.Hosting;

[assembly: HostingStartup(typeof(AzureSignIn))]

public sealed class AzureSignIn : IHostingStartup
{
    public void Configure(IWebHostBuilder builder) =>
        builder.ConfigureServices(services => services.AddAzureDatabaseIdentity());
}
```

The `NuGet.config` beside them names the feed with your Elsa version: nuget.org, or for a preview [Elsa's own feed](try-a-preview.md#add-your-own-activities) as well. The Dockerfile keeps every file that the base image already has:

```dockerfile
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
COPY AzureSignIn.csproj AzureSignIn.cs NuGet.config /src/
RUN dotnet publish /src/AzureSignIn.csproj -c Release -o /out

FROM elsaworkflows/elsa-foundation-host:<version>
USER root
COPY --from=build /out /tmp/azure
RUN cp -r --update=none /tmp/azure/. /app/ && rm -rf /tmp/azure
USER $APP_UID
ENV ASPNETCORE_HOSTINGSTARTUPASSEMBLIES=AzureSignIn
ENTRYPOINT ["tini", "--", "dotnet", "exec", "--additional-deps", "/app/AzureSignIn.deps.json", "Elsa.Foundation.Host.dll"]
```

### With another source of passwords

`AddAzureDatabaseIdentity` takes any `TokenCredential`, and uses `DefaultAzureCredential` without one. For another cloud's short-lived passwords, register your own [`IPostgreSqlDataSources`](../foundation/Persistence/src/Core/README.md#postgresql-connections-without-a-password) in the same place. That needs no Azure package.

## PostgreSQL

The host must already use PostgreSQL. Both hosts use SQLite until you choose another engine:

- On the Foundation image, [select it for the packages](host-feeds/pinning-and-closures.md#selecting-the-ef-provider-engine).
- On both, set [`Elsa:Persistence:EntityFramework:Provider`](docker.md#environment-variables) to `PostgreSql`.
- The workflow engine (`WorkflowsRuntimeHosting`) and the token store (`FoundationIdentityOpenIddict`) don't follow that setting. Set `Provider` on them too, and leave the engine's `SqlitePath` empty.
- A feature that names its own `Provider` or `ConnectionString` in the shell file keeps it. Change or clear the ones that still name SQLite.

1. Leave the password out of every connection string. The user name is the name of the identity.

   ```json
   "ConnectionStrings": { "Elsa": "Host=<server>.postgres.database.azure.com;Database=elsa;Username=elsa-app;SslMode=VerifyFull" }
   ```

   Set the environment variable `AZURE_TOKEN_CREDENTIALS` to `WorkloadIdentityCredential` or `ManagedIdentityCredential`. The host then tries only that one, and a wrong setup fails at once with a clear error.

2. Create the roles as the Microsoft Entra administrator of the server, in the database `postgres`:

   ```sql
   SELECT * FROM pgaadauth_create_principal('elsa-migrator', false, false);
   SELECT * FROM pgaadauth_create_principal('elsa-app', false, false);
   ```

3. Create the database, and give the roles their rights in it before the first migration:

   ```sql
   GRANT CREATE, USAGE ON SCHEMA public TO "elsa-migrator";
   GRANT CREATE ON DATABASE elsa TO "elsa-migrator";
   GRANT USAGE ON SCHEMA public TO "elsa-app";
   ```

   Then as `elsa-migrator`, so that they hold for every table it creates later:

   ```sql
   ALTER DEFAULT PRIVILEGES GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO "elsa-app";
   ALTER DEFAULT PRIVILEGES GRANT USAGE, SELECT ON SEQUENCES TO "elsa-app";
   ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO "elsa-app";
   ```

A connection string with a password, or with a `Passfile`, still signs in with that. So one host can use both.

### Applying migrations

`dotnet elsa persistence apply` reads only the connection string. Get a token as `elsa-migrator` just before you run it, and pass it as the password:

```bash
token=$(az account get-access-token --resource-type oss-rdbms --query accessToken --output tsv)
export ELSA_EF_CONNECTION="Host=<server>.postgres.database.azure.com;Database=elsa;Username=elsa-migrator;Password=$token;SslMode=VerifyFull"
dotnet elsa persistence apply --host "<host directory>" --all --provider PostgreSql --connection-env ELSA_EF_CONNECTION
```

Run it a second time with `--modules Engine` instead of `--all`, which leaves the engine out.

### When a token expires

PostgreSQL checks the token when a connection opens. A connection that is open stays usable, and each new one gets a token that is still valid. When Azure can't give a token, new connections fail as they do when the database is away: a request gets a 503, and the background work tries again until tokens are back. A wrong identity looks the same, so read the first error in the log.

## Azure SQL

The connection string selects the identity, and the driver renews its tokens:

```text
Server=<server>.database.windows.net;Database=elsa;Authentication=Active Directory Workload Identity;User ID=<client id>
```

Use `Active Directory Managed Identity` outside AKS. Leave `User ID` out for a system-assigned identity.

Create the users as the Microsoft Entra administrator, in Elsa's database:

```sql
CREATE USER [elsa-migrator] FROM EXTERNAL PROVIDER;
ALTER ROLE db_ddladmin ADD MEMBER [elsa-migrator];
ALTER ROLE db_datareader ADD MEMBER [elsa-migrator];
ALTER ROLE db_datawriter ADD MEMBER [elsa-migrator];

CREATE USER [elsa-app] FROM EXTERNAL PROVIDER;
ALTER ROLE db_datareader ADD MEMBER [elsa-app];
ALTER ROLE db_datawriter ADD MEMBER [elsa-app];
GRANT VIEW DEFINITION TO [elsa-app]; -- the engine checks its indexes at start
```

To apply the migrations, start one host as `elsa-migrator` with the policy `AutoMigrate`, and stop it once it is ready. The other hosts keep `Validate`. In an image of your own, `dotnet-elsa` can't do this, because it doesn't load the added package.

The database needs the [two settings of any SQL Server database](sql-server-and-mysql.md#sql-server).
