using Elsa.Weaver.Core.Context;
using Elsa.Weaver.Core.Providers;

namespace Elsa.Weaver.Context;

internal sealed class DefaultWeaverContextSanitizer : IWeaverContextSanitizer
{
    public ValueTask<IReadOnlyCollection<WeaverContextAttachment>> SanitizeAsync(IReadOnlyCollection<WeaverContextAttachment> attachments, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IReadOnlyCollection<WeaverContextAttachment>>(attachments.Select(x => x.Sensitivity == WeaverContextSensitivity.Secret
            ? x with
            {
                Id = WeaverProviderPrimitives.NewId(),
                Sensitivity = WeaverContextSensitivity.SecretRedacted,
                Content = null,
                SourceId = null,
                Label = "Redacted context",
                Summary = "Secret context was redacted before provider use.",
                References = new Dictionary<string, string>(),
                Target = null,
                Client = null,
                WeaverScopes = [],
                Scope = "redacted"
            }
            : x).ToList());
    }
}
