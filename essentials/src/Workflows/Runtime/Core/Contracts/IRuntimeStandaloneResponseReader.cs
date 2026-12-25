using System.Text.Json;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>Availability of a standalone actor's committed reply.</summary>
public enum RuntimeStandaloneResponseState { Pending, Missing, TooLarge, Ready, Refused }

/// <summary>Opaque reply and exact actor from a committed prepared start.</summary>
public sealed class RuntimeStandaloneResponse(RuntimeStandaloneResponseState state, string? actorReference = null, JsonElement? payload = null)
{
    public RuntimeStandaloneResponseState State { get; } = state;
    public string? ActorReference { get; } = actorReference;
    public JsonElement? Payload { get; } = payload;
}

/// <summary>Reads the exact committed reply after the caller authorizes the standalone source.</summary>
public interface IRuntimeStandaloneResponseReader
{
    ValueTask<RuntimeStandaloneResponse> ReadAsync(TriggerScope scope, string sourceOutboxItemId, CancellationToken cancellationToken);
}
