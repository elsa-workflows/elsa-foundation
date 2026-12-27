using System.Text.Json;
using System.Text.Unicode;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Durable;

/// <summary>The composed engine's supported data types, fixed for each actor at registration.</summary>
internal sealed class WorkflowContributions
{
    private readonly HashSet<Type> _types = [];

    private WorkflowContributions() { }

    internal static WorkflowContributions? For(Elsa.Actors.Core.IActorType actor)
    {
        if (actor is not IActorContributions declaration) return null;
        if (declaration.ContributionTypes is not { Count: > 0 } types)
            throw new NotSupportedException($"Actor '{actor.Type}' declared no contribution types.");
        var rules = new WorkflowContributions();
        foreach (var type in types)
            if ((type != typeof(ActorValueRecord) && type != typeof(WorkflowOutputProjection)) || !rules._types.Add(type))
                throw new NotSupportedException($"Actor '{actor.Type}' requires distinct, supported contribution types.");
        return rules;
    }

    internal bool Accepts<T>() => _types.Contains(typeof(T));

    internal static (object Snapshot, bool OnFinish) Snapshot(object data) => data switch
    {
        ActorValueRecord { Payload: { } bytes } value => (value with { Payload = [.. bytes] }, false),
        WorkflowOutputProjection output => (SnapshotOutput(output), true),
        _ => (data, false)
    };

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
