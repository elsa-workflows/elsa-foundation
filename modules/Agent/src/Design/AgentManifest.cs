using System.Text.Json;
using Elsa.Agent.Core;

namespace Elsa.Agent.Design;

/// <summary>Implementation settings only; the generic activity contract owns public input/result members.</summary>
internal sealed record AgentManifest(
    string Instructions,
    AgentModelReference Model,
    JsonElement Settings,
    IReadOnlyDictionary<string, JsonElement> InputConstraints,
    IReadOnlyDictionary<string, JsonElement> ResultConstraints,
    AgentTurnLimits Limits,
    bool AllowContinuity = false);
