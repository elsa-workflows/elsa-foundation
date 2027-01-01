using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Management.Descriptors;
using Elsa.Secrets.Management.List;
using Elsa.Secrets.Management.Rotate;
using Elsa.Secrets.Management.Update;
using Elsa.Serialization.Core;

namespace Elsa.Secrets;

/// <summary>
/// Every body the Secrets API reads or writes. The metadata is generated because the framework caches reflected
/// metadata statically, and that cache would keep this module's types alive after the module is unloaded.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(SecretMetadata))]
[JsonSerializable(typeof(ListSecretsResponse))]
[JsonSerializable(typeof(SecretPickerRequest))]
[JsonSerializable(typeof(SecretPickerResponse))]
[JsonSerializable(typeof(SecretDescriptorsResponse))]
[JsonSerializable(typeof(CreateSecretRequest))]
[JsonSerializable(typeof(UpdateSecretApiRequest))]
[JsonSerializable(typeof(RotateSecretApiRequest))]
[JsonSerializable(typeof(SecretTestResult))]
internal partial class SecretsJsonContext : JsonSerializerContext
{
    internal static SecretsJsonContext WireContext { get; } = new(CreateWireOptions());

    private static JsonSerializerOptions CreateWireOptions()
    {
        var options = JsonBaseline.CreateCopy();
        StrictDateTimeConverters.Configure(options, apiMode: true);
        options.Converters.Add(new JsonStringEnumConverter<SecretStatus>(JsonNamingPolicy.CamelCase));
        options.Converters.Add(new JsonStringEnumConverter<SecretStoreCapabilities>(JsonNamingPolicy.CamelCase));
        return options;
    }
}
