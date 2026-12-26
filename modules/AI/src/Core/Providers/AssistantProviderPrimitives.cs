using Elsa.Primitives.Identity;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Turns;

namespace Elsa.AI.Core.Providers;

/// <summary>
/// Small primitives shared verbatim by the provider adapters (issue #414 item 3): the event id
/// generator, the error-event factory, and the context-attachment sensitivity gate. Extracting these
/// gives the security-relevant <see cref="CanIncludeContent"/> gate a single source of truth, so a
/// change to what content may reach a provider lands in one place for every adapter.
/// </summary>
public static class AssistantProviderPrimitives
{
    /// <summary>Generates a fresh event/call id using Elsa's short identity format.</summary>
    public static string NewId() => ShortIdentityGenerator.Generate(DateTimeOffset.UtcNow);

    /// <summary>Builds a provider error <see cref="AssistantStreamEvent"/> with a fresh id and current timestamp.</summary>
    public static AssistantStreamEvent Error(string code, string message, int statusCode)
        => new(NewId(), AssistantStreamEventKind.Error, null, null, new AssistantError(code, message, statusCode), DateTimeOffset.UtcNow, AssistantResultKind.Error);

    /// <summary>
    /// Sensitivity gate deciding whether a context attachment's <see cref="AssistantContextAttachment.Content"/>
    /// may be sent to a provider. Internal-and-below content is always allowed; Sensitive content is allowed
    /// only when the provider is configured to include it. Confidential and above are never included.
    /// </summary>
    public static bool CanIncludeContent(AssistantContextAttachment attachment, bool includeSensitiveContextContent)
        => attachment.Sensitivity <= AssistantContextSensitivity.Internal
           || (includeSensitiveContextContent && attachment.Sensitivity <= AssistantContextSensitivity.Sensitive);
}
