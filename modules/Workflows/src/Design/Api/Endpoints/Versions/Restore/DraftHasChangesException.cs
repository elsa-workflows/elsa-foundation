namespace Elsa.Workflows.Design.Api.Endpoints.Versions.Restore;

/// <summary>Thrown when restoring a version would replace changes in the draft that are not saved as a version.</summary>
internal sealed class DraftHasChangesException()
    : Exception("The draft has changes that are not saved as a version. Save the draft as a version first, or confirm that the changes may be replaced.");
