using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model;

internal sealed record RegisteredWorkRequest(string Name, JsonNode? Arguments, string Node, string WaitId, string EffectKey,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PublicWaitId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OpeningWaitPrefix = null);

internal sealed record OpeningWaitHandle(string Id, string Prefix);

public sealed partial class Frame
{
    // The module's wait identity survives new physical work deliveries on the same activity frame.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? RegisteredWorkPublicWaitId { get; set; }

    [JsonIgnore]
    internal OpeningWaitHandle? OpeningWait { get; set; }
}

internal static class RegisteredWork
{
    internal const string Kind = "registered-work";
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);
    private const string Prefix = Kind + "/";

    internal static string Key(string wait) => Prefix + wait;
    internal static string? WaitId(string key) => key.StartsWith(Prefix, StringComparison.Ordinal) ? key[Prefix.Length..] : null;
}

internal sealed partial class Burst
{
    private void RegisterWork(Frame frame, string wait, RegisteredWorkTrigger work)
    {
        var publicWait = frame.RegisteredWorkPublicWaitId ?? wait;
        if (work.OpeningWaitPrefix is { } prefix)
            publicWait = frame.OpeningWait is { } opening && opening.Prefix == prefix ? opening.Id : wait;
        frame.RegisteredWorkPublicWaitId = publicWait;
        var arguments = new RegisteredWorkRequest(work.Name, work.Arguments, frame.Node, wait,
            EffectKeyOf(frame, IterationPath(frame)) + "/work/" + wait, publicWait == wait ? null : publicWait, work.OpeningWaitPrefix);
        var timeout = work.Timeout ?? RegisteredWork.DefaultTimeout;
        // Durable deadlines have millisecond resolution. Keep a positive sub-millisecond request positive.
        var budget = (long)Math.Ceiling(timeout.TotalMilliseconds);
        var key = RegisteredWork.Key(wait);
        var pool = options.JobPool?.Invoke(work.Name);
        turn.StartRegisteredWork(key, arguments, TimeSpan.FromMilliseconds(budget), pool);
        _s.Waits[wait] = new(frame.Id, RegisteredWork.Kind, key)
        {
            OpeningWaitPrefix = arguments.OpeningWaitPrefix,
            PublicWaitId = arguments.OpeningWaitPrefix is null ? null : arguments.PublicWaitId,
            Job = turn.SavesWaitRecipes
                ? new Contract.JobSpec(key, JsonSerializer.Serialize(arguments)) { Deadline = checked(turn.Now + budget), Pool = pool }
                : null
        };
    }

    private bool HandleRegisteredWork(Contract.JobFinished result)
    {
        if (RegisteredWork.WaitId(result.Key) is not { } id) return false;
        if (_s.Waits.TryGetValue(id, out var wait) && wait.Kind == RegisteredWork.Kind && wait.Key == result.Key)
            Resume(id, Values.From(result));
        return true;
    }
}
