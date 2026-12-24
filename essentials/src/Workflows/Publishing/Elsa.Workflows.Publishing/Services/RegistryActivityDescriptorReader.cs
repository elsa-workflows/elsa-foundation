extern alias ActivityContracts;

using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>Reads the registered activity descriptor that a catalog row or executable node pins.</summary>
internal static class RegistryActivityDescriptorReader
{
    // Catalog reconciliation writes registered descriptors through the composed payload serializer,
    // whose built-in enum converter uses member names.
    private static readonly JsonSerializerOptions Options = new(DescriptorPayloadSerializer.Options)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>The pinned descriptor, or null when another consumer owns the payload.</summary>
    public static Contracts.ActivityDescriptor? Read(RuntimeActivityDescriptor descriptor)
    {
        if (descriptor.ConsumerKey != Contracts.ActivityRegistry.CatalogConsumer)
            return null;

        try
        {
            return descriptor.SchemaVersion == RuntimeActivityDescriptor.InitialSchemaVersion &&
                descriptor.Payload.Deserialize<Contracts.ActivityDescriptor>(Options) is
                    { Type: not null, Version: not null, Inputs: not null, Outputs: not null, Outcomes: not null } registered &&
                (registered.Result is not null || registered.Outputs.Count == 0)
                    ? registered
                    : throw new ArgumentException("The registered activity descriptor is invalid.");
        }
        catch (JsonException error)
        {
            throw new ArgumentException("The registered activity descriptor is invalid.", error);
        }
    }
}
