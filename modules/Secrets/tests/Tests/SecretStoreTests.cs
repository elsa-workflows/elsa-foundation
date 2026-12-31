using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Encryption;
using Elsa.Secrets.Core.Stores;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class SecretStoreTests
{
    [Fact]
    public async Task Encrypted_Store_Protects_Stored_Value()
    {
        var store = new EncryptedSecretStore(new DefaultSecretValueProtector(new DefaultSecretKeyRing(Microsoft.Extensions.Options.Options.Create(new SecretsOptions { EncryptionKey = "test-key" }))));
        var secret = Secret(SecretStoreNames.Encrypted);
        var version = Assert.Single(secret.Versions);

        version.Payload = await store.WriteAsync(new(secret, version, SecretPayload.FromValue("clear-text")));
        var read = await store.ReadAsync(new(secret, version));

        Assert.Equal("clear-text", read!.Value);
        Assert.NotEqual("clear-text", version.Payload.Metadata["protectedValue"]);
    }

    [Fact]
    public async Task Configuration_Store_Reads_From_Configuration_Key()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Secrets:ApiKey"] = "configured" }).Build();
        var store = new ConfigurationSecretStore(configuration);
        var secret = Secret(SecretStoreNames.Configuration);
        var version = Assert.Single(secret.Versions);
        version.Payload.Metadata[SecretPayload.ConfigurationKeyMetadataName] = "Secrets:ApiKey";

        var read = await store.ReadAsync(new(secret, version));

        Assert.Equal("configured", read!.Value);
    }

    [Fact]
    public async Task Encrypted_Store_Test_Surfaces_Unavailable_Failure()
    {
        var store = new EncryptedSecretStore(new DefaultSecretValueProtector(new DefaultSecretKeyRing(Microsoft.Extensions.Options.Options.Create(new SecretsOptions { EncryptionKey = "test-key" }))));
        var secret = Secret(SecretStoreNames.Encrypted);
        var version = Assert.Single(secret.Versions);

        var result = await store.TestAsync(new(secret, version));

        Assert.False(result.Succeeded);
        Assert.Equal("unavailable", result.Code);
    }

    [Fact]
    public async Task Configuration_Store_Test_Surfaces_NotFound_Failure()
    {
        var configuration = new ConfigurationBuilder().Build();
        var store = new ConfigurationSecretStore(configuration);
        var secret = Secret(SecretStoreNames.Configuration);
        var version = Assert.Single(secret.Versions);

        var result = await store.TestAsync(new(secret, version));

        Assert.False(result.Succeeded);
        Assert.Equal("not-found", result.Code);
    }

    private static Secret Secret(string storeName) => new()
    {
        Id = "store-test",
        Name = "payments.api",
        StoreName = storeName,
        Versions = [new SecretVersion { Version = 1 }]
    };
}
