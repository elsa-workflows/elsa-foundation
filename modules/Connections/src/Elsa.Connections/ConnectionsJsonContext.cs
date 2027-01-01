using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Management.Update;
using Elsa.Connections.Core.Types;
using Elsa.Connections.Management.Descriptors;
using Elsa.Connections.Management.List;
using Elsa.Connections.OAuth;
using Elsa.Serialization.Core;

namespace Elsa.Connections;

[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ConnectionMetadata))]
[JsonSerializable(typeof(ListConnectionsResponse))]
[JsonSerializable(typeof(ConnectionDescriptorsResponse))]
[JsonSerializable(typeof(ConnectionPickerRequest))]
[JsonSerializable(typeof(ConnectionPickerResponse))]
[JsonSerializable(typeof(CreateConnectionRequest))]
[JsonSerializable(typeof(UpdateConnectionRequest))]
[JsonSerializable(typeof(ConnectionTestResult))]
[JsonSerializable(typeof(OAuthRedirectUriResponse))]
[JsonSerializable(typeof(OAuthAuthorizeUrlResponse))]
[JsonSerializable(typeof(OAuthCallbackBody))]
internal partial class ConnectionsJsonContext : JsonSerializerContext
{
    internal static ConnectionsJsonContext WireContext { get; } = new(CreateWireOptions());

    private static JsonSerializerOptions CreateWireOptions()
    {
        var options = JsonBaseline.CreateCopy();
        StrictDateTimeConverters.Configure(options, apiMode: true);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}
