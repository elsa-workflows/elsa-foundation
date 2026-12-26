using Elsa.Events.Core.Contracts;
using Elsa.AI.Core.Capabilities;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Tools;

namespace Elsa.AI.Core.Contributions;

/// <summary>Sequential context fan-in, populated by one aggregator over installed context sources.</summary>
public sealed class AssistantContextCollecting(AssistantContextRequest request) : IEvent
{
    public AssistantContextRequest Request { get; } = request;
    public ICollection<AssistantContextAttachment> Attachments { get; } = [];
    public ICollection<AssistantContributionDiagnostic> Diagnostics { get; } = [];
}

/// <summary>Sequential capability fan-in; duplicate identities are a composition failure.</summary>
public sealed class AssistantCapabilitiesCollecting : IEvent
{
    public ICollection<AssistantCapability> Capabilities { get; } = [];
}

/// <summary>Sequential tool fan-in over the existing installed tool contract, before per-turn admission.</summary>
public sealed class AssistantToolsCollecting : IEvent
{
    public ICollection<IAssistantTool> Tools { get; } = [];
}
