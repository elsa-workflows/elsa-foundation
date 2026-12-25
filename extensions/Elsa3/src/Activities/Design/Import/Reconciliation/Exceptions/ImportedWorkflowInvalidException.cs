using Elsa.Workflows.Design.Validations.Core.Models;

namespace Elsa3.Activities.Design.Import.Reconciliation.Exceptions;

/// <summary>An imported workflow breaks a rule of the design validation, so a host would refuse it.</summary>
internal sealed class ImportedWorkflowInvalidException(IReadOnlyList<ValidationError> errors)
    : Exception(string.Join(" ", errors.Select(error => $"{error.Type} at '{error.Path}': {error.Message}")))
{
    /// <summary>The errors that keep the workflow from being published; warnings are left out.</summary>
    public IReadOnlyList<ValidationError> Errors { get; } = errors;
}
