using System.Text.Json;
using Elsa.Agent.Core.Sources;
using Elsa.Persistence.Core;
using Elsa.Serialization.Core;

namespace Elsa.Agent.Persistence.EntityFrameworkCore.Stores;

/// <summary>The stored form of an agent's source.</summary>
internal static class AgentSourceContentFormat
{
    public const string Profile = "elsa.agent-source/1";

    public static AgentSourceContent Read(string profile, string content)
    {
        if (profile != Profile) throw new SourceRevisionException("profile-unsupported");
        return JsonSerializer.Deserialize<AgentSourceContent>(content, JsonBaseline.Options) ?? throw new SourceRevisionException("content-invalid");
    }

    public static string Write(AgentSourceContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(content.Instructions);
        ArgumentNullException.ThrowIfNull(content.Model);
        ArgumentException.ThrowIfNullOrWhiteSpace(content.Model.ProviderKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(content.Model.ConnectionName);
        ArgumentException.ThrowIfNullOrWhiteSpace(content.Model.ModelId);
        if (content.Limits is null || content.Limits.MaximumModelCalls < 1 || content.Limits.TimeoutMilliseconds < 1)
            throw new ArgumentException("Agent request limits must be positive.");
        foreach (var members in new[] { content.Inputs, content.Results })
        {
            ArgumentNullException.ThrowIfNull(members);
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in members)
            {
                if (member is null || string.IsNullOrWhiteSpace(member.Key) || member.Key.StartsWith('$') || !keys.Add(member.Key) ||
                    string.IsNullOrWhiteSpace(member.Name) || member.Type is null || string.IsNullOrWhiteSpace(member.Type.Alias) || !Enum.IsDefined(member.Type.CollectionKind))
                    throw new ArgumentException("Agent contract members must have unique stable keys and declared types.");
            }
        }
        return JsonSerializer.Serialize(content, JsonBaseline.Options);
    }
}
