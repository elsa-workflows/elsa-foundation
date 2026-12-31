using Elsa.Activities.Design.Core.Models;

namespace Elsa.Agent.Design;

/// <summary>The problems an agent can have, with the guidance that an author sees in the editor.</summary>
internal static class AgentDiagnostics
{
    public static IReadOnlyList<ActivityProviderDiagnosticDescriptor> Public { get; } = Array.AsReadOnly<ActivityProviderDiagnosticDescriptor>([
        new("agent.manifest.invalid", "The saved agent configuration cannot be read.", "Review the agent settings. If this draft was imported, recreate it using the current agent editor."),
        new("agent.manifest.schema", "This agent uses an unsupported configuration version.", "Update the installed Agent module or recreate the draft using its current editor."),
        new("agent.manifest.bounds", "The agent configuration is too large or too deeply nested.", "Shorten the instructions and simplify the input or result constraints before checking again."),
        new("agent.manifest.instructions", "Agent instructions are required.", "Enter instructions of 1 to 32,768 characters in Designer.", "/instructions", "Edit instructions"),
        new("agent.manifest.instructions-length", "Agent instructions exceed 32,768 characters.", "Shorten the instructions to at most 32,768 characters.", "/instructions", "Edit instructions"),
        new("agent.manifest.model", "A complete model connection has not been selected.", "In Designer, choose a model connection with a configured model or deployment. Create or update it in Connections if none is available.", "/model", "Choose model connection"),
        new("agent.manifest.settings", "Model settings must be a JSON object.", "Review the model settings in Designer or recreate a malformed imported draft.", "/settings", "Review model settings"),
        new("agent.manifest.constraints", "The agent's input or result constraints are missing.", "Restore the input and result constraint objects or recreate this imported draft using the current agent editor."),
        new("agent.manifest.limits", "Execution limits are missing.", "Set execution limits in Designer's Advanced settings.", "/limits", "Edit execution limits"),
        new("agent.manifest.model-calls", "The maximum number of model calls is outside the allowed range.", "Enter a whole number from 1 to 32 in Advanced settings.", "/limits/maximumModelCalls", "Edit model-call limit"),
        new("agent.manifest.timeout", "The agent timeout is outside the allowed range.", "Enter a timeout from 1 to 1,800 seconds in Advanced settings.", "/limits/timeoutMilliseconds", "Edit timeout"),
        new("agent.manifest.output-tokens", "The output-token limit must be a positive whole number.", "Clear the optional limit or enter a positive whole number supported by the selected model.", "/limits/maximumOutputTokens", "Edit output-token limit"),
        new("agent.model.provider", "The selected model provider is unavailable or registered more than once.", "Choose a connection from an available model provider. Ask an administrator to check provider registration if the problem persists.", "/model", "Choose model connection"),
        new("agent.model.unavailable", "The selected model connection cannot be used right now.", "Choose another authorized model connection, or check its endpoint, credentials and access policy in Connections, then check again.", "/model", "Review model connection"),
        new("agent.model.capability", "The selected model cannot meet this agent's result or token requirements.", "Choose a model that supports the result schema, or reduce the maximum output-token limit.", "/model", "Review model connection"),
        new("agent.model.settings", "The model settings do not match the selected provider's requirements.", "Review the settings supported by the selected model in Designer.", "/settings", "Review model settings"),
        new("agent.contract.outcome", "Agents require the single Done outcome.", "Restore the Done outcome in the activity's Outcomes tab."),
        new("agent.contract.reserved", "An output uses a reserved agent result name.", "Rename outputs using the reserved $ name or $result reference key in the Outputs tab."),
        new("agent.contract.default", "An input default does not match its type or schema.", "Use a literal default that satisfies the input's type and constraints, or remove that default.")
    ]);

    /// <summary>The subject of a problem when no draft or definition is known.</summary>
    public static ActivityDiagnosticSubject ProviderSubject { get; } = new("ActivityDefinition", AgentRuntimeIds.ProviderKey);

    public static ActivityDiagnostic Problem(string code, string message, ActivityDiagnosticSubject subject, string? path = null) =>
        new(code, ActivityDiagnosticSeverity.Error, message, subject, new(AgentRuntimeIds.ProviderKey, path));
}
