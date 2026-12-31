
namespace Elsa.AI.Core.Context;

public interface IAssistantContextSanitizer
{
    ValueTask<IReadOnlyCollection<AssistantContextAttachment>> SanitizeAsync(IReadOnlyCollection<AssistantContextAttachment> attachments, CancellationToken cancellationToken = default);
}
