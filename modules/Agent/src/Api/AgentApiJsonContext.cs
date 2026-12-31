using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Agent.Api.ModelProviders;
using Elsa.Agent.Api.Sources;
using Elsa.Agent.Core.Sources;
using Elsa.Serialization.Core;

namespace Elsa.Agent.Api;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(AgentSourceCreate))]
[JsonSerializable(typeof(AgentSourceSave))]
[JsonSerializable(typeof(AgentSourceRead))]
[JsonSerializable(typeof(AgentSourceHistory))]
[JsonSerializable(typeof(AgentSourceRevisionRead))]
[JsonSerializable(typeof(AgentSourceSnapshotRead))]
[JsonSerializable(typeof(AgentSourceAllHistory))]
[JsonSerializable(typeof(AgentRevisionPage))]
[JsonSerializable(typeof(AgentSourceFork))]
[JsonSerializable(typeof(AgentSourceList))]
[JsonSerializable(typeof(AgentSourceCapture))]
[JsonSerializable(typeof(AgentSourceDiscard))]
[JsonSerializable(typeof(AgentSourceDraft))]
[JsonSerializable(typeof(AgentSourcePage))]
[JsonSerializable(typeof(AgentDefinitionPage))]
[JsonSerializable(typeof(AgentSourceRevision))]
[JsonSerializable(typeof(IReadOnlyList<AgentSourceRevision>))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(AgentModelProvidersResponse))]
[JsonSerializable(typeof(AgentModelCapabilitiesRequest))]
[JsonSerializable(typeof(AgentModelCapabilitiesView))]
internal partial class AgentApiJsonContext : JsonSerializerContext
{
    internal static AgentApiJsonContext WireContext { get; } = new(CreateWireOptions());

    private static JsonSerializerOptions CreateWireOptions()
    {
        var options = JsonBaseline.CreateCopy();
        options.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
        StrictDateTimeConverters.Configure(options, apiMode: true);
        return options;
    }
}
