using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native;

internal sealed record RegisteredWorkRequest(string Name, JsonNode? Arguments, string Node, string WaitId, string EffectKey,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PublicWaitId = null);

public sealed partial class Frame
{
    // The module's wait identity survives new physical work deliveries on the same activity frame.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? RegisteredWorkPublicWaitId { get; set; }
}

internal static class RegisteredWork
{
    internal const string Kind = "registered-work";
    private const string Prefix = Kind + "/";

    internal static string Key(string wait) => Prefix + wait;
    internal static string? WaitId(string key) => key.StartsWith(Prefix, StringComparison.Ordinal) ? key[Prefix.Length..] : null;
}

internal sealed partial class Burst
{
    private void RegisterWork(Frame frame, string wait, RegisteredWorkTrigger work)
    {
        var key = RegisteredWork.Key(wait);
        var publicWait = frame.RegisteredWorkPublicWaitId ??= wait;
        var arguments = new RegisteredWorkRequest(work.Name, work.Arguments, frame.Node, wait,
            EffectKeyOf(frame, IterationPath(frame)) + "/work/" + wait, publicWait == wait ? null : publicWait);
        turn.StartRegisteredWork(key, arguments, work.Timeout);
        _s.Waits.Add(wait, new(frame.Id, RegisteredWork.Kind, key)
        {
            Job = turn.SavesWaitRecipes ? new Contract.JobSpec(key, JsonSerializer.Serialize(arguments))
            {
                Deadline = work.Timeout is { } timeout ? checked(turn.Now + (long)timeout.TotalMilliseconds) : null
            } : null
        });
    }

    private bool HandleRegisteredWork(Contract.JobFinished result)
    {
        if (RegisteredWork.WaitId(result.Key) is not { } id) return false;
        if (_s.Waits.TryGetValue(id, out var wait) && wait.Kind == RegisteredWork.Kind && wait.Key == result.Key)
            Resume(id, Values.From(result));
        return true;
    }
}
