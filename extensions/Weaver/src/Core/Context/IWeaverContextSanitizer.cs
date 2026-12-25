
namespace Elsa.Weaver.Core.Context;

public interface IWeaverContextSanitizer
{
    ValueTask<IReadOnlyCollection<WeaverContextAttachment>> SanitizeAsync(IReadOnlyCollection<WeaverContextAttachment> attachments, CancellationToken cancellationToken = default);
}
