namespace Elsa.Activities.Design.Api.Models;

internal sealed record ActivityCandidateValidationView(string State, ActivityDraftValidationView? Validation = null);
