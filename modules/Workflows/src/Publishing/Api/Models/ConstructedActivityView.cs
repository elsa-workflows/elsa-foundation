using System.Text.Json;

namespace Elsa.Workflows.Publishing.Api.Models;

/// <summary>An authored activity-version contract projected without runtime activation.</summary>
internal sealed record ConstructedActivityView(
    string ActivityVersionId,
    JsonElement DescriptorPayload,
    IReadOnlyList<ArgumentView> Inputs,
    IReadOnlyList<ArgumentView> Outputs);

internal sealed record ArgumentView(string ReferenceKey, string Name, string TypeName);
