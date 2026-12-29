using System.Text.Json;
using System.Text.Unicode;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>Snapshot and checkpoint policy for the composed engine.</summary>
internal static class WorkflowContributions
{
    internal static readonly ContributionRule Value = ContributionRule.For<ActorValueRecord>(
        value => value.Payload is { } bytes ? value with { Payload = [.. bytes] } : value);
    internal static readonly ContributionRule Output = ContributionRule.For<WorkflowOutputProjection>(SnapshotOutput, onFinish: true);
    private static readonly ContributionRule[] Rules = [Value, Output];

    internal static ReadOnlySpan<ContributionRule> Supported => Rules;

    internal static ReadOnlySpan<InMemoryContributionMapping> InMemory => InMemoryWorkflowContributions.Supported;

    private static WorkflowOutputProjection SnapshotOutput(WorkflowOutputProjection output)
    {
        if (string.IsNullOrEmpty(output.Names) || !FoundationMetadataLimits.FitsContent(output.Names, FoundationMetadataLimits.RootContentBytes) ||
            output.Value is { Length: > FoundationMetadataLimits.RootContentBytes })
            throw new InvalidOperationException("The terminal projection exceeds the checkpoint budget or has no names.");

        // Readers index the names even for redacted views. Validate the exact bytes that will be staged.
        var bytes = output.Value?.ToArray();
        try
        {
            var names = JsonSerializer.Deserialize<string[]>(output.Names);
            if (names is not { Length: > 0 } || names.Any(name => name is null) || names.Distinct(StringComparer.Ordinal).Count() != names.Length)
                throw new InvalidOperationException("A terminal projection requires distinct output names.");
            if (bytes is not null)
            {
                var reader = new Utf8JsonReader(bytes);
                if (!Utf8.IsValid(bytes) || !reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                    throw new InvalidOperationException("Retained outputs must be a UTF-8 JSON object.");
                // Reading a token alone does not decode escaped surrogate pairs.
                while (reader.Read())
                    if (reader.ValueIsEscaped && reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName)
                        _ = reader.GetString();
            }
        }
        catch (JsonException error)
        {
            throw new InvalidOperationException("The terminal projection is not valid JSON.", error);
        }
        return new(output.Names, bytes);
    }
}
