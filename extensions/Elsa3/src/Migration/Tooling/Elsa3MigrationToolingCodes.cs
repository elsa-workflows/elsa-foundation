namespace Elsa3.Migration.Tooling;

/// <summary>
/// The migration tooling's own finding codes (spec 1237 Q13). Valid JSON that holds no Elsa 3 definition reuses
/// <see cref="Elsa3.Models.Elsa3MigrationDiagnosticCodes.UnsupportedInputKind"/>.
/// </summary>
internal static class Elsa3MigrationToolingCodes
{
    /// <summary>An input file that is not valid JSON.</summary>
    public const string InputUnreadable = "ELS3-MIGRATION-INPUT-UNREADABLE";

    /// <summary>
    /// A file holds an Elsa 3 definition (version id, definition id, root), but one part of it is not in a form the
    /// migration reads. The finding's path names that part; none of the file's text is kept.
    /// </summary>
    public const string DefinitionUnreadable = "ELS3-MIGRATION-DEFINITION-UNREADABLE";

    /// <summary>A definition with no published version; its latest version converts instead (Info).</summary>
    public const string NoPublishedVersion = "ELS3-MIGRATION-NO-PUBLISHED-VERSION";

    /// <summary>
    /// An older selected workflow version: imported for its findings, neither published nor exported, as in startup
    /// reconciliation (Info).
    /// </summary>
    public const string SupersededVersion = "ELS3-MIGRATION-SUPERSEDED-VERSION";

    /// <summary>A run-level import refusal that carries no code of its own.</summary>
    public const string ImportRefused = "ELS3-MIGRATION-IMPORT-REFUSED";

    /// <summary>A selected definition that a run-level refusal kept from being applied.</summary>
    public const string RunRefused = "ELS3-MIGRATION-RUN-REFUSED";

    /// <summary>
    /// Elsa 4 refused to compile the workflow at publish with a message that carries no code; the finding carries that
    /// message as it is (#6315, spec Q14).
    /// </summary>
    public const string CompileRefused = "ELS3-MIGRATION-COMPILE-REFUSED";

    /// <summary>
    /// The workflow was not published because a workflow it dispatches was not; <c>blockedBy</c> names that one when it
    /// is a definition of the run (#6315).
    /// </summary>
    public const string DispatchTargetNotPublished = "ELS3-MIGRATION-DISPATCH-TARGET-NOT-PUBLISHED";

    /// <summary>
    /// A reusable workflow was published although a workflow of this run that it starts was not. Elsa 4 checks a
    /// dispatch target when a workflow is published, not when a reusable activity is, so the step fails when it runs.
    /// A warning: the reusable is published and exported.
    /// </summary>
    public const string ReusableDispatchTargetNotPublished = "ELS3-MIGRATION-REUSABLE-DISPATCH-TARGET-NOT-PUBLISHED";
}
