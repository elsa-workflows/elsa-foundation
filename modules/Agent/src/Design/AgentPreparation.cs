using Elsa.Activities.Design.Core.Models;
using Elsa.Agent.Core;

namespace Elsa.Agent.Design;

/// <summary>The descriptor to publish, or the problems that prevent it.</summary>
internal sealed record AgentPreparation(AgentRuntimeDescriptor? Descriptor, IReadOnlyList<ActivityDiagnostic> Diagnostics);
