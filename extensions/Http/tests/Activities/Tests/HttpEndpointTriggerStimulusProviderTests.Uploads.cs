using System.Text.Json;
using Elsa.Activities.Http.Activities;
using Elsa.Http.Core.Routing;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Activities.Http.Tests;

/// <summary>Spec 1247 D5: the upload limits are publish-fixed literals stamped onto the trigger binding metadata.</summary>
public sealed partial class HttpEndpointTriggerStimulusProviderTests
{
    [Fact]
    public void Describe_StampsTheUploadLimits_AndDropsBlankEntries()
    {
        var bindings = new Dictionary<string, RuntimeInputBinding>(StringComparer.OrdinalIgnoreCase)
        {
            [nameof(HttpEndpoint.Path)] = LiteralBinding(nameof(HttpEndpoint.Path), "upload"),
            [nameof(HttpEndpoint.FileSizeLimit)] = LiteralJsonBinding(nameof(HttpEndpoint.FileSizeLimit), "1024"),
            [nameof(HttpEndpoint.AllowedFileExtensions)] = RawLiteralBinding(nameof(HttpEndpoint.AllowedFileExtensions), """[".txt", " ", ""]"""),
            [nameof(HttpEndpoint.AllowedMimeTypes)] = RawLiteralBinding(nameof(HttpEndpoint.AllowedMimeTypes), """["text/plain"]""")
        };

        var metadata = Assert.Single(_provider.Describe(NodeWith(bindings, authorCanStartWorkflow: true)).Descriptors).Metadata;

        Assert.Equal("1024", metadata[HttpEndpointRouting.FileSizeLimitMetadataKey]);
        Assert.Equal([".txt"], JsonSerializer.Deserialize<string[]>(metadata[HttpEndpointRouting.AllowedFileExtensionsMetadataKey]));
        Assert.Equal(["text/plain"], JsonSerializer.Deserialize<string[]>(metadata[HttpEndpointRouting.AllowedMimeTypesMetadataKey]));
        Assert.DoesNotContain(HttpEndpointRouting.BlockedFileExtensionsMetadataKey, metadata.Keys);
    }

    [Theory]
    [InlineData(nameof(HttpEndpoint.FileSizeLimit))]
    [InlineData(nameof(HttpEndpoint.AllowedFileExtensions))]
    [InlineData(nameof(HttpEndpoint.BlockedFileExtensions))]
    [InlineData(nameof(HttpEndpoint.AllowedMimeTypes))]
    public void Describe_Throws_WhenUploadLimitNonLiteral(string input)
    {
        var bindings = new Dictionary<string, RuntimeInputBinding>(StringComparer.OrdinalIgnoreCase)
        {
            [nameof(HttpEndpoint.Path)] = LiteralBinding(nameof(HttpEndpoint.Path), "upload"),
            [input] = ExpressionBinding(input)
        };

        Assert.Throws<ArgumentException>(() => _provider.Describe(NodeWith(bindings, authorCanStartWorkflow: true)));
    }

    [Theory]
    [InlineData("\".txt\"")]
    [InlineData("[5]")]
    [InlineData("[\".txt\", {}]")]
    public void Describe_Throws_WhenUploadListIsNotAnArrayOfStrings(string rawJson)
    {
        var bindings = new Dictionary<string, RuntimeInputBinding>(StringComparer.OrdinalIgnoreCase)
        {
            [nameof(HttpEndpoint.Path)] = LiteralBinding(nameof(HttpEndpoint.Path), "upload"),
            [nameof(HttpEndpoint.BlockedFileExtensions)] = RawLiteralBinding(nameof(HttpEndpoint.BlockedFileExtensions), rawJson)
        };

        Assert.Throws<ArgumentException>(() => _provider.Describe(NodeWith(bindings, authorCanStartWorkflow: true)));
    }
}
