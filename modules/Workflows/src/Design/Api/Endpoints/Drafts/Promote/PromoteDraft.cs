using Elsa.Workflows.Design.Api.Models;

namespace Elsa.Workflows.Design.Api.Endpoints.Drafts.Promote;

internal sealed record PromoteDraft(string? OperationKey, string DraftId, string? RequestedVersion = null);
