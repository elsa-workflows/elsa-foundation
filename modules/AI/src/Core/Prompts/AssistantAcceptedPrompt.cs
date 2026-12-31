using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Sessions;

namespace Elsa.AI.Core.Prompts;

/// <summary>The recorded message of an accepted prompt, with what was left out or already known.</summary>
public sealed record AssistantAcceptedPrompt(AssistantMessage Message, IReadOnlyCollection<AssistantViolation> Warnings);
