using Elsa.Primitives.Identity;
using Elsa.Weaver.Core.Context;
using Elsa.Weaver.Core.Turns;

namespace Elsa.Weaver.Core.Providers;

/// <summary>
/// Small primitives shared verbatim by the provider adapters (issue #414 item 3): the event id
/// generator, the error-event factory, and the context-attachment sensitivity gate. Extracting these
/// gives the security-relevant <see cref="CanIncludeContent"/> gate a single source of truth, so a
/// change to what content may reach a provider lands in one place for every adapter.
/// </summary>
public static class WeaverProviderPrimitives
{
    /// <summary>Generates a fresh event/call id using Elsa's short identity format.</summary>
    public static string NewId() => ShortIdentityGenerator.Generate(DateTimeOffset.UtcNow);

    /// <summary>Builds a provider error <see cref="WeaverStreamEvent"/> with a fresh id and current timestamp.</summary>
    public static WeaverStreamEvent Error(string code, string message, int statusCode)
        => new(NewId(), WeaverStreamEventKind.Error, null, null, new WeaverError(code, message, statusCode), DateTimeOffset.UtcNow, WeaverResultKind.Error);

    /// <summary>
    /// Sensitivity gate deciding whether a context attachment's <see cref="WeaverContextAttachment.Content"/>
    /// may be sent to a provider. Internal-and-below content is always allowed; Sensitive content is allowed
    /// only when the provider is configured to include it. Confidential and above are never included.
    /// </summary>
    public static bool CanIncludeContent(WeaverContextAttachment attachment, bool includeSensitiveContextContent)
        => attachment.Sensitivity <= WeaverContextSensitivity.Internal
           || (includeSensitiveContextContent && attachment.Sensitivity <= WeaverContextSensitivity.Sensitive);
}
