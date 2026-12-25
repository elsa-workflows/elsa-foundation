using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Activities.Bpmn.Tests;

/// <summary>Builds the catalog row that a registered activity class gets.</summary>
internal static class RegisteredActivityRow
{
    public static ActivityDefinitionVersion Of<TActivity>(string? id = null) where TActivity : class, IActivityImplementation
    {
        using var module = new ServiceCollection().AddActivity<TActivity>().BuildServiceProvider();
        var descriptor = module.GetRequiredService<ActivityRegistration>().Descriptor;
        var definitionId = $"definition:{typeof(TActivity).Name}";
        return new(descriptor.Version, definitionId)
        {
            Id = id ?? typeof(TActivity).FullName!,
            Definition = new ActivityDefinition { Id = definitionId, ActivityTypeKey = descriptor.Type, Category = "BPMN" },
            ProviderKey = ActivityRegistry.CatalogConsumer,
            ProviderSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
            ConsumerKey = ActivityRegistry.CatalogConsumer,
            ConsumerSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
            DescriptorPayload = JsonSerializer.SerializeToElement(descriptor, JsonSerializerOptions.Web),
            Inputs = [.. descriptor.Inputs.Select(input => new InputDefinition(input.Key, input.Key, new TypeReference(input.Type), null, input.Key, null, input.IsNullable,
                IsRequired: input.Required, DefaultValue: input.DefaultValue, DefaultSyntax: input.DefaultSyntax))],
            DesignFacets = descriptor.Structure is { } structure
                ? [new(structure.Kind, structure.SchemaVersion, JsonSerializer.SerializeToElement(new { }))]
                : []
        };
    }
}
