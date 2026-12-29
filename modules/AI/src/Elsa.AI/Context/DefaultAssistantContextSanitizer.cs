using Elsa.AI.Core.Context;
using Elsa.AI.Core.Providers;

namespace Elsa.AI.Context;

internal sealed class DefaultAssistantContextSanitizer : IAssistantContextSanitizer
{
    public ValueTask<IReadOnlyCollection<AssistantContextAttachment>> SanitizeAsync(IReadOnlyCollection<AssistantContextAttachment> attachments, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IReadOnlyCollection<AssistantContextAttachment>>(attachments.Select(x => x.Sensitivity == AssistantContextSensitivity.Secret
            ? x with
            {
                Id = AssistantProviderPrimitives.NewId(),
                Sensitivity = AssistantContextSensitivity.SecretRedacted,
                Content = null,
                SourceId = null,
                Label = "Redacted context",
                Summary = "Secret context was redacted before provider use.",
                References = new Dictionary<string, string>(),
                Target = null,
                Client = null,
                AssistantScopes = [],
                Scope = "redacted"
            }
            : x).ToList());
    }
}
