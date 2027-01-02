using CShells;
using CShells.AspNetCore.Configuration;
using CShells.DependencyInjection;
using CShells.Lifecycle;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Resolution;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Elsa.Secrets.Persistence.EntityFrameworkCore.Stores;
using Elsa.Secrets.Persistence.EntityFrameworkCore.Tests.Support;
using Elsa.Secrets.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Secrets.Persistence.EntityFrameworkCore.Tests;

/// <summary>
/// Selected-backend journeys: configuration-driven catalog, management create/update,
/// runtime resolve, host restart, persist. Does not boot <c>Elsa.Workbench</c> Program (full
/// product composition / OpenIddict). Does not flip committed Workbench defaults.
/// </summary>
public sealed class SecretsPersistenceHostJourneyTests
{
    private const string EntityFrameworkBackend = "entity-framework";
    private const string SecretName = "Payments.Journey";
    private const string SecretValue = "phase-3-secret";

    [Fact]
    public void Host_catalog_discovers_workbench_shaped_secrets_features()
    {
        var names = SecretsHostCatalog.Assemblies()
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsAbstract: false, IsInterface: false } && typeof(CShells.Features.IShellFeature).IsAssignableFrom(type))
            .Select(type => type.GetCustomAttributes(typeof(CShells.Features.ShellFeatureAttribute), inherit: false)
                .OfType<CShells.Features.ShellFeatureAttribute>()
                .FirstOrDefault()?.Name)
            .Where(name => name is not null)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("Secrets", names);
        Assert.Contains("SecretsEntityFrameworkCore", names);
    }

    [Fact]
    public async Task Configuration_entity_framework_create_resolve_restart_persists()
    {
        var path = NewDbPath("ef");
        try
        {
            await RunJourneyAsync(
                firstStart: EntityFrameworkShells(path, "AutoMigrate"),
                restart: EntityFrameworkShells(path, "Validate"),
                expectedRecordStore: typeof(EfSecretRecordStore),
                expectedBackend: EntityFrameworkBackend);
        }
        finally
        {
            DeleteSqliteFiles(path);
        }
    }

    private static async Task RunJourneyAsync(
        string firstStart,
        string restart,
        Type expectedRecordStore,
        string expectedBackend)
    {
        await using (var host = await SecretsHostCatalog.StartAsync(firstStart))
        {
            var shell = await host.Services.GetRequiredService<IShellRegistry>().GetOrActivateAsync(SecretsHostCatalog.ShellName);
            await using (var scope = shell.ServiceProvider.CreateAsyncScope())
            {
                AssertSelectedBackend(scope.ServiceProvider, expectedRecordStore, expectedBackend);

                SecretTestIdentity.SignIn(scope.ServiceProvider, SecretsHostCatalog.TenantId, SecretAdministration.WritePermission);
                var manager = scope.ServiceProvider.GetRequiredService<ISecretAdministration>();
                var created = await manager.CreateAsync(
                    SecretsHostCatalog.TenantId,
                    new CreateSecretRequest
                    {
                        Name = SecretName,
                        DisplayName = "Journey secret",
                        TypeName = SecretTypeNames.Text,
                        StoreName = SecretStoreNames.Encrypted,
                        Value = SecretValue
                    });
                Assert.Equal(SecretName, created.Name);
                Assert.Null(created.Description);

                var resolved = await scope.ServiceProvider
                    .GetRequiredService<ISecretValueResolver>()
                    .ResolveAsync(SecretsHostCatalog.TenantId, new SecretReference(SecretName.ToUpperInvariant(), SecretTypeNames.Text));
                Assert.True(resolved.Succeeded);
                Assert.Equal(SecretValue, resolved.Value);

                var updated = await manager.UpdateAsync(SecretsHostCatalog.TenantId, SecretName, "Journey secret updated");
                Assert.Equal("Journey secret updated", updated.DisplayName);

                await AssertRevisionConflictAsync(scope.ServiceProvider);
                await SecretRecordScenarios.SaveAndFindLongIdentityAsync(
                    scope.ServiceProvider.GetRequiredService<ISecretRecordStore>(), SecretsHostCatalog.TenantId);
            }

            await host.StopAsync();
        }

        await using (var host = await SecretsHostCatalog.StartAsync(restart))
        {
            var shell = await host.Services.GetRequiredService<IShellRegistry>().GetOrActivateAsync(SecretsHostCatalog.ShellName);
            await using var scope = shell.ServiceProvider.CreateAsyncScope();
            AssertSelectedBackend(scope.ServiceProvider, expectedRecordStore, expectedBackend);

            SecretTestIdentity.SignIn(scope.ServiceProvider, SecretsHostCatalog.TenantId, SecretAdministration.ReadPermission);
            var found = await scope.ServiceProvider
                .GetRequiredService<ISecretAdministration>()
                .FindAsync(SecretsHostCatalog.TenantId, SecretName.ToLowerInvariant());
            Assert.NotNull(found);
            Assert.Equal(SecretName, found.Name);
            Assert.Equal("Journey secret updated", found.DisplayName);

            var resolved = await scope.ServiceProvider
                .GetRequiredService<ISecretValueResolver>()
                .ResolveAsync(SecretsHostCatalog.TenantId, new SecretReference(SecretName.ToUpperInvariant()));
            Assert.True(resolved.Succeeded);
            Assert.Equal(SecretValue, resolved.Value);

            await SecretRecordScenarios.CheckLongIdentityAsync(
                scope.ServiceProvider.GetRequiredService<ISecretRecordStore>(), SecretsHostCatalog.TenantId);
        }
    }

    private static async Task AssertRevisionConflictAsync(IServiceProvider services)
    {
        var recordStore = services.GetRequiredService<ISecretRecordStore>();
        var current = await recordStore.FindWithRevisionAsync(SecretsHostCatalog.TenantId, SecretName);
        Assert.NotNull(current);

        current.Secret.Description = "OCC winner";
        var saved = await recordStore.SaveAsync(current.Secret, current.Revision);
        Assert.Equal(SecretRevisionSaveStatus.Saved, saved.Status);

        current.Secret.Description = "stale overwrite";
        var stale = await recordStore.SaveAsync(current.Secret, current.Revision);
        Assert.Equal(SecretRevisionSaveStatus.Conflict, stale.Status);

        var persisted = await recordStore.FindAsync(SecretsHostCatalog.TenantId, SecretName.ToLowerInvariant());
        Assert.NotNull(persisted);
        Assert.Equal("OCC winner", persisted.Description);
    }

    private static void AssertSelectedBackend(IServiceProvider services, Type recordStoreType, string backend)
    {
        Assert.IsType(recordStoreType, services.GetRequiredService<ISecretRecordStore>());
        Assert.Equal(backend, services.GetRequiredService<SecretRecordStoreBackend>().Name);
    }

    private static string EntityFrameworkShells(string path, string migratePolicy) =>
        $$"""
        {
          "CShells": {
            "Shells": {
              "secrets-persistence": {
                "Name": "secrets-persistence",
                "Configuration": {
                  "Elsa": { "Persistence": { "EntityFramework": { "Migrate": { "Policy": "{{migratePolicy}}" } } } }
                },
                "Features": {
                  "Secrets": {
                    "EncryptionKey": "{{SecretsHostCatalog.EncryptionKey}}"
                  },
                  "SecretsEntityFrameworkCore": {
                    "Provider": "Sqlite",
                    "ConnectionString": "Data Source={{path.Replace("\\", "/")}};Cache=Shared;Pooling=False"
                  }
                }
              }
            }
          }
        }
        """;

    private static string NewDbPath(string suffix) =>
        Path.Join(Path.GetTempPath(), $"elsa-secrets-journey-{suffix}-{Guid.NewGuid():N}.db");

    private static void DeleteSqliteFiles(string path)
    {
        File.Delete(path);
        File.Delete($"{path}-wal");
        File.Delete($"{path}-shm");
    }
}
