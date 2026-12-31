using System.Text.Json;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Api.Services;
using Elsa.Activities.Design.Core.Models;
using Elsa.Primitives.Diagnostics;
using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;

namespace Elsa.Activities.Design.Api.Drafts;

/// <summary>
/// Keeps credentials out of the stored drafts of reusable activities: the credential-literal rule that a workflow definition
/// passes before it is stored, applied to the activities inside a draft.
/// </summary>
internal sealed class ActivityDraftCredentialAdmission(
    IEnumerable<IActivityDataSelectionDocumentProjector> projectors,
    ICredentialLiteralValidator validator)
{
    /// <summary>
    /// Refuses <paramref name="state"/>, the content for draft <paramref name="draft"/>, when an activity in it holds a
    /// credential or can't be checked for one. The refusal never carries the value.
    /// </summary>
    public async ValueTask AdmitAsync(ActivityDiagnosticSubject draft, ActivityDefinitionDraftState state, CancellationToken cancellationToken)
    {
        foreach (var projector in projectors)
        {
            IReadOnlyList<ValidationError> refusals;
            try
            {
                if (await ReadRootAsync(projector, draft.Id, state, cancellationToken) is not { } root)
                    continue;
                refusals = await validator.Validate(new([], root, [], [], null), cancellationToken);
            }
            // What structure handlers throw for a nested activity they can't read. The message can quote the draft.
            catch (Exception exception) when (
                exception is JsonException or ArgumentException or InvalidOperationException && !DatabaseFailures.IsTemporary(exception))
            {
                throw Refused("An activity inside the draft can't be read, so it can't be checked for credentials.", []);
            }

            if (refusals.Count > 0)
                throw Refused(
                    string.Join(' ', refusals.Select(refusal => refusal.Message)),
                    [.. refusals.Select(refusal => new ActivityDiagnostic(
                        refusal.Type, ActivityDiagnosticSeverity.Error, refusal.Message, draft,
                        ActivityDataSelectionDraftValidator.Location(state.Provider.ProviderKey, refusal.Path)))]);
        }
    }

    private static async ValueTask<ActivityNode?> ReadRootAsync(
        IActivityDataSelectionDocumentProjector projector,
        string draftId,
        ActivityDefinitionDraftState state,
        CancellationToken cancellationToken)
    {
        try
        {
            var document = await projector.TryProjectAsync(
                state.Provider, state.Contract, draftId, ActivityDataSelectionSnapshot.Hash(state), cancellationToken);
            return document?.RootActivity;
        }
        catch (ActivityDataSelectionRejectedException rejected)
        {
            // An unfinished draft can be stored, so its activities are judged as far as they can be read.
            return rejected.Document?.RootActivity;
        }
    }

    private static ActivityAuthoringException Refused(string message, IReadOnlyList<ActivityDiagnostic> diagnostics) =>
        new(422, "activity.draft.refused", "Activity draft refused", message, diagnostics);
}
