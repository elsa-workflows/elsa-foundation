using System.Collections.Frozen;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Activities.Design.Import.Reconciliation.Models;
using Elsa3.Mapping.Services;
using Elsa3.Models;
using static Elsa3.Migration.Tooling.Elsa3MigrationComponentKind;
using static Elsa3.Migration.Tooling.Elsa3MigrationRemedy;

namespace Elsa3.Migration.Tooling;

/// <summary>
/// The code table of the migration report (spec 1237 FR-015, FR-016, FR-016a, FR-019): every code the converter, the
/// import, reconciliation and the tooling emit, mapped to a remedy, a component kind for component codes, a routine mark,
/// and, where the emitted text may carry input the converter does not redact, a fixed text. A code from Elsa 4 that the
/// table does not list gets <see cref="Elsa3MigrationRemedy.PatchDefinition"/> and <see cref="UnlistedText"/>, except a
/// publish finding that carries Elsa 4's own message (a publication diagnostic or a compilation refusal), which keeps it
/// (#6315, spec Q14). Two Elsa 4 codes are listed: a publication refused because the host lacks the part that runs a
/// step has no remedy in the definition (<see cref="RuntimeConsumerRefusal"/>).
/// <c>Elsa3MigrationCodeTableTests</c> fails when an Elsa 3 code has no entry.
/// </summary>
internal static class Elsa3MigrationCodeTable
{
    /// <summary>The report text of an Elsa 4 code the table does not list; its own message may quote script source.</summary>
    public const string UnlistedText = "Elsa 4 refused this definition while it was imported or published. The Elsa 4 message is not copied into the report because it can quote the definition's content.";

    /// <summary>The report guidance of an Elsa 4 code the table does not list.</summary>
    public const string UnlistedGuidance = "Look up the code in the Elsa 4 documentation, inspect the definition at the reported path, and change it, or report a converter gap.";

    private static readonly Elsa3MigrationCodeTableEntry Patch = new(PatchDefinition);
    private static readonly Elsa3MigrationCodeTableEntry NoEquivalent = new(None);
    private static readonly Elsa3MigrationCodeTableEntry Unlisted = new(PatchDefinition, FixedText: UnlistedText, FixedGuidance: UnlistedGuidance);

    private static readonly FrozenDictionary<string, Elsa3MigrationCodeTableEntry> Entries = Build().ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Gets every listed code, for the completeness test.</summary>
    public static IEnumerable<string> Codes => Entries.Keys;

    /// <summary>Whether the code has an entry of its own.</summary>
    public static bool Contains(string code) => Entries.ContainsKey(code);

    /// <summary>Gets the code's entry, or the default for an unlisted (Elsa 4) code.</summary>
    public static Elsa3MigrationCodeTableEntry Get(string code) => Entries.GetValueOrDefault(code, Unlisted);

    private static Dictionary<string, Elsa3MigrationCodeTableEntry> Build() => new(StringComparer.Ordinal)
    {
        // Models: Elsa3MigrationDiagnosticCodes.
        [Elsa3MigrationDiagnosticCodes.UnsupportedInputKind] = new(PatchDefinition,
            FixedText: "This input holds no Elsa 3 workflow definition that the migration can read.",
            FixedGuidance: "Export authored Elsa 3 workflow definitions (a definition or an array of them per file), or remove the file from the export."),
        [Elsa3MigrationDiagnosticCodes.LiveInstanceResumeUnsupported] = NoEquivalent,
        [Elsa3MigrationDiagnosticCodes.DefinitionMappingFailed] = Patch,

        // Models: Elsa3ActivityDiagnosticCodes (ELS3-ACTIVITY-*, ELS3-LITERAL-*, ELS3-BEHAVIOUR-*).
        [Elsa3ActivityDiagnosticCodes.LiteralKeyAmbiguous] = Patch,
        [Elsa3ActivityDiagnosticCodes.LiteralKeyRewritten] = Patch,
        [Elsa3ActivityDiagnosticCodes.LiteralDateOffsetMissing] = Patch,
        [Elsa3ActivityDiagnosticCodes.LiteralDateInterpreted] = Patch,
        [Elsa3ActivityDiagnosticCodes.LiteralDateWallClock] = Patch,
        [Elsa3ActivityDiagnosticCodes.UnmappedType] = new(BuildComponent, Activity),
        [Elsa3ActivityDiagnosticCodes.AmbiguousAlias] = Patch,
        [Elsa3ActivityDiagnosticCodes.NoCounterpart] = NoEquivalent,
        [Elsa3ActivityDiagnosticCodes.VersionUnavailable] = Patch,
        [Elsa3ActivityDiagnosticCodes.StructureUnreadable] = Patch,
        [Elsa3ActivityDiagnosticCodes.UnknownMember] = Patch,
        [Elsa3ActivityDiagnosticCodes.MemberSemanticsChanged] = Patch,
        [Elsa3ActivityDiagnosticCodes.ValueOutsideContract] = Patch,
        [Elsa3ActivityDiagnosticCodes.HttpAuthorizationLiteral] = Patch,
        [Elsa3ActivityDiagnosticCodes.HttpTimeoutUnknown] = Patch,
        [Elsa3ActivityDiagnosticCodes.VariableValueUnconvertible] = Patch,
        [Elsa3ActivityDiagnosticCodes.NullUnconvertible] = Patch,
        [Elsa3ActivityDiagnosticCodes.OutputNotRepresentable] = Patch,
        [Elsa3ActivityDiagnosticCodes.RemovedInputBound] = Patch,
        [Elsa3ActivityDiagnosticCodes.RequiredInputUnbound] = Patch,
        [Elsa3ActivityDiagnosticCodes.UnsupportedMode] = Patch,
        [Elsa3ActivityDiagnosticCodes.GraphConversionPending] = Patch,
        [Elsa3ActivityDiagnosticCodes.GraphDuplicateNodeId] = Patch,
        [Elsa3ActivityDiagnosticCodes.GraphConnectionInvalid] = Patch,
        [Elsa3ActivityDiagnosticCodes.GraphOutcomeUnmapped] = Patch,
        [Elsa3ActivityDiagnosticCodes.GraphJoinUnsupported] = Patch,
        [Elsa3ActivityDiagnosticCodes.GraphLoopUnsupported] = Patch,
        [Elsa3ActivityDiagnosticCodes.GraphStartAmbiguous] = Patch,
        [Elsa3ActivityDiagnosticCodes.GraphStartTriggerMisplaced] = Patch,
        [Elsa3ActivityDiagnosticCodes.ReusableFinishUnsupported] = Patch,
        [Elsa3ActivityDiagnosticCodes.ReusableUndeclaredOutput] = Patch,
        [Elsa3ActivityDiagnosticCodes.NestingTooDeep] = Patch,
        [Elsa3ActivityDiagnosticCodes.DuplicateInputBinding] = Patch,
        [Elsa3ActivityDiagnosticCodes.DispatchInputUndeclared] = Patch,
        // ELS3-BEHAVIOUR-* are Reconsider warnings; the remedy applies only if one is ever emitted at Error.
        // Retired by spec 1247 FR-012; kept, as every retired code is.
        [Elsa3ActivityDiagnosticCodes.FormPostNotParsed] = Patch,
        [Elsa3ActivityDiagnosticCodes.RequestSizeNoOutcome] = Patch,
        [Elsa3ActivityDiagnosticCodes.UploadAboveInline] = Patch,
        [Elsa3ActivityDiagnosticCodes.DispatchInputNames] = Patch,
        [Elsa3ActivityDiagnosticCodes.DispatchTargetComputed] = Patch,
        [Elsa3ActivityDiagnosticCodes.BulkDispatchTargetComputed] = Patch,
        // Retired by #6339; kept, as every retired code is.
        [Elsa3ActivityDiagnosticCodes.AuthHeaderUnvalidated] = Patch,
        [Elsa3ActivityDiagnosticCodes.HttpAuthorizationUseConnection] = Patch,
        [Elsa3ActivityDiagnosticCodes.HttpParsedContentJson] = Patch,
        [Elsa3ActivityDiagnosticCodes.HttpParsedContentText] = Patch,
        [Elsa3ActivityDiagnosticCodes.HttpContentTextOnly] = Patch,
        [Elsa3ActivityDiagnosticCodes.WhilePersistedCondition] = Patch,
        [Elsa3ActivityDiagnosticCodes.ForZeroStepFaults] = Patch,
        [Elsa3ActivityDiagnosticCodes.BreakStopsAtParallel] = Patch,
        [Elsa3ActivityDiagnosticCodes.ForkWaitAnyCancellation] = Patch,
        [Elsa3ActivityDiagnosticCodes.RunAsynchronouslyNotCarried] = Patch,
        [Elsa3ActivityDiagnosticCodes.ExecuteWorkflowDurable] = Patch,
        // Workflow options (#6068): a refused option is changed in Elsa 3 and exported again; for the warnings the author
        // picks a persistence mode, or republishes consumers to take a newer version.
        [Elsa3ActivityDiagnosticCodes.CommitStrategyNotCarried] = Patch,
        [Elsa3ActivityDiagnosticCodes.LogPersistenceNotCarried] = Patch,
        [Elsa3ActivityDiagnosticCodes.ConsumersPinned] = Patch,
        // #6290: the author makes the script return a declared outcome.
        [Elsa3ActivityDiagnosticCodes.ComputedOutcomeUndeclared] = Patch,
        // #6932: only an author who looks at the variable after the loop has something to change.
        [Elsa3ActivityDiagnosticCodes.LoopValueNotKept] = Patch,
        [Elsa3ActivityDiagnosticCodes.WorkflowOptionUnsupported] = Patch,
        // BulkDispatchWorkflows (spec 1242): the author adds the target to the export, reroutes Completed or Canceled,
        // or stops reading what Elsa 3 passed a branch about the child; the behaviour changes are the author's to accept.
        [Elsa3ActivityDiagnosticCodes.BulkDispatchTargetUnknown] = Patch,
        [Elsa3ActivityDiagnosticCodes.BulkDispatchOutcomeRoute] = Patch,
        [Elsa3ActivityDiagnosticCodes.BulkDispatchChildResultRead] = Patch,
        [Elsa3ActivityDiagnosticCodes.BulkDispatchItemInputs] = Patch,
        [Elsa3ActivityDiagnosticCodes.BulkDispatchCapped] = Patch,
        [Elsa3ActivityDiagnosticCodes.WaitedChildCancelledWithParent] = Patch,
        [Elsa3ActivityDiagnosticCodes.BulkDispatchOuterWrite] = Patch,
        [Elsa3ActivityDiagnosticCodes.NullTakesElsa4Default] = Patch,
        [Elsa3ActivityDiagnosticCodes.OutcomeUndeclared] = Patch,
        [Elsa3ActivityDiagnosticCodes.OutcomeUnreached] = Patch,
        [Elsa3ActivityDiagnosticCodes.HttpResponseJsonVariant] = Patch,
        // Log (spec 1254): the operator routes the category in the Elsa 4 host's logging; the texts are the author's to check.
        [Elsa3ActivityDiagnosticCodes.LogDestination] = Patch,
        [Elsa3ActivityDiagnosticCodes.LogArgumentsByName] = Patch,
        [Elsa3ActivityDiagnosticCodes.DeadConnectionRemoved] = Patch,
        [Elsa3ActivityDiagnosticCodes.SwitchModeAtRunTime] = Patch,
        // The null-policy record the converter adds to every definition: routine, so a definition can still go smoothly.
        [Elsa3ActivityDiagnosticCodes.NullPolicies] = new(PatchDefinition, Routine: true),

        // Mapping: Elsa3ImportDiagnosticCodes (VF-IMP-*, ELS3-*).
        [Elsa3ImportDiagnosticCodes.DanglingReference] = Patch,
        [Elsa3ImportDiagnosticCodes.AmbiguousReference] = Patch,
        [Elsa3ImportDiagnosticCodes.CrossFrameReference] = Patch,
        [Elsa3ImportDiagnosticCodes.UnresolvableReferenceShape] = Patch,
        // C#, Python, unmatchable calls and forbidden capabilities: there is nothing to build, the script changes.
        [Elsa3ImportDiagnosticCodes.ForbiddenCapability] = Patch,
        [Elsa3ImportDiagnosticCodes.IdentityNormalization] = Patch,
        [Elsa3ImportDiagnosticCodes.DynamicAccessor] = Patch,
        [Elsa3ImportDiagnosticCodes.UnsupportedShape] = Patch,
        [Elsa3ImportDiagnosticCodes.IncompatibleValue] = Patch,
        [Elsa3ImportDiagnosticCodes.LiveInstanceState] = NoEquivalent,
        [Elsa3ImportDiagnosticCodes.ResolutionDiffers] = Patch,
        [Elsa3ImportDiagnosticCodes.ShadowedCandidate] = Patch,
        [Elsa3ImportDiagnosticCodes.DotNetMemberUsage] = Patch,
        [Elsa3ImportDiagnosticCodes.ToJsonRewritten] = Patch,
        [Elsa3ImportDiagnosticCodes.DateAssumedUtc] = Patch,
        [Elsa3ImportDiagnosticCodes.DateInterpretationApplied] = Patch,
        [Elsa3ImportDiagnosticCodes.ScriptOutcomeCatchAll] = Patch,
        [Elsa3ImportDiagnosticCodes.UntypedResultIntoTypedInput] = Patch,
        [Elsa3ImportDiagnosticCodes.SetterOfUndeclaredVariable] = Patch,
        [Elsa3ImportDiagnosticCodes.VariableTypeUnregistered] = new(BuildComponent, VariableType),
        [Elsa3ImportDiagnosticCodes.ObjectAsText] = Patch,
        [Elsa3ImportDiagnosticCodes.LiquidFileMember] = Patch,
        [Elsa3ImportDiagnosticCodes.MemoryStorageUnsupported] = new(BuildComponent, StorageDriver),
        [Elsa3ImportDiagnosticCodes.CustomStorageDriverUnsupported] = new(BuildComponent, StorageDriver),
        // A host function already provides the name, so nothing is left to build (spec Q11).
        [Elsa3ImportDiagnosticCodes.ReplacedFunctionReference] = Patch,
        // The input changes a value it read: the change moves into a Run JavaScript step, or onto a local copy (#5894).
        [Elsa3ImportDiagnosticCodes.InputChangesVariable] = Patch,
        // Elsa 3 converted the value on the write; the author makes the variable Object and checks its readers.
        [Elsa3ImportDiagnosticCodes.SetVariableTypedFromExpression] = Patch,
        // Elsa 3 converted the value on the capture; the author gives the variable the output's type or Object.
        [Elsa3ImportDiagnosticCodes.CaptureIntoAnotherType] = Patch,
        // A call or value read a registered prefixed host function may take over (FR-016a).
        [Elsa3ImportDiagnosticCodes.HostFunctionMissing] = new(BuildComponent, JavaScriptFunction),

        // Import: ReusableActivityImportDiagnosticCodes (ELS3-REUSABLE-*).
        [ReusableActivityImportDiagnosticCodes.DuplicateSourceVersion] = Patch,
        [ReusableActivityImportDiagnosticCodes.DuplicateNodeId] = Patch,
        [ReusableActivityImportDiagnosticCodes.InvalidSource] = Patch,
        [ReusableActivityImportDiagnosticCodes.MissingReference] = Patch,
        [ReusableActivityImportDiagnosticCodes.AmbiguousReference] = Patch,
        [ReusableActivityImportDiagnosticCodes.UnsupportedReference] = Patch,
        [ReusableActivityImportDiagnosticCodes.UnsupportedTrigger] = Patch,
        [ReusableActivityImportDiagnosticCodes.DependencyCycle] = Patch,
        [ReusableActivityImportDiagnosticCodes.PlanChanged] = Patch,
        [ReusableActivityImportDiagnosticCodes.SelectionNotClosed] = Patch,
        [ReusableActivityImportDiagnosticCodes.SelectionInvalid] = Patch,
        [ReusableActivityImportDiagnosticCodes.CollectionExpired] = Patch,
        [ReusableActivityImportDiagnosticCodes.IdempotencyConflict] = Patch,
        [ReusableActivityImportDiagnosticCodes.IdentityCollision] = Patch,
        [ReusableActivityImportDiagnosticCodes.UnsupportedStartTrigger] = Patch,
        [ReusableActivityImportDiagnosticCodes.PublishingUnavailable] = Patch,
        [ReusableActivityImportDiagnosticCodes.DependencyNotPublished] = Patch,
        // The finding names the target by its definition name and id, which the report lists anyway.
        [ReusableActivityImportDiagnosticCodes.DispatchTargetIsActivity] = Patch,
        // An info (#6068): the activity is listed under its oldest version's category.
        [ReusableActivityImportDiagnosticCodes.CategoryFromOldestVersion] = Patch,

        // Reconciliation: Elsa3ReconciliationDiagnosticCodes (ELS3-RECONCILE-*). Skips are reported at Error. Their causes
        // can carry an Elsa 4 message, so the report writes a fixed text.
        [Elsa3ReconciliationDiagnosticCodes.DuplicateInput] = new(PatchDefinition,
            FixedText: "Another input carries the same source version id, or the same definition id and version.",
            FixedGuidance: "Keep one copy of the definition version in the export."),
        // A blocked definition is fixed by fixing its root, whose own finding carries the real remedy (data-model).
        [Elsa3ReconciliationDiagnosticCodes.BlockedByDependency] = new(PatchDefinition,
            FixedText: "A reusable definition this one uses was refused or not published, so this one was not imported.",
            FixedGuidance: "Fix the definitions named under blockedBy first, then run the migration again."),
        [Elsa3ReconciliationDiagnosticCodes.PublishFailed] = new(PatchDefinition,
            FixedText: "The imported workflow could not be published. Publishing stopped at its first error, so later publication errors may be hidden until this one is fixed.",
            FixedGuidance: "Fix the publication finding of this definition and run the migration again."),

        // Elsa 4 publication readiness: the host lacks the part that runs a step. No change in Elsa 3 lifts it.
        [RuntimeConsumerRefusal.SchemaUnsupported] = new(None, FixedText: RuntimeConsumerRefusal.GeneralText, FixedGuidance: RuntimeConsumerRefusal.Guidance),
        [RuntimeConsumerRefusal.Missing] = new(None, FixedText: RuntimeConsumerRefusal.GeneralText, FixedGuidance: RuntimeConsumerRefusal.Guidance),

        // The tooling's own codes (spec Q13).
        [Elsa3MigrationToolingCodes.InputUnreadable] = new(PatchDefinition,
            FixedText: "This input file is not valid JSON.",
            FixedGuidance: "Export the definition again, or remove the file from the export."),
        [Elsa3MigrationToolingCodes.DefinitionUnreadable] = new(PatchDefinition,
            FixedText: "This file holds an Elsa 3 workflow definition, but one part of it is not in a form the migration reads, so the definition was not converted. " +
                       "The path of this finding names that part ('$' is the definition, or the element of the file's array).",
            FixedGuidance: "Open the definition in Elsa 3 Studio, save it and export it again: Elsa 3 then writes it in its current form. " +
                           "When the same path is reported again for the new export, the migration does not read that part of an Elsa 3 definition yet: report the path and the Elsa 3 version that wrote the export."),
        [Elsa3MigrationToolingCodes.NoPublishedVersion] = new(PatchDefinition,
            FixedText: "This definition has no published version, so its latest version was converted.",
            FixedGuidance: "Check that the latest version is the one to migrate."),
        [Elsa3MigrationToolingCodes.SupersededVersion] = new(PatchDefinition,
            FixedText: "A newer version of this definition was selected, so this version's workflow was imported for its findings only and is neither published nor exported.",
            FixedGuidance: "Nothing to do unless this version is the one to migrate."),
        [Elsa3MigrationToolingCodes.ImportRefused] = new(PatchDefinition,
            FixedText: "The import refused the selection as a whole, so no selected definition was applied.",
            FixedGuidance: "The import gave no further detail. The usual causes are a definition that holds a password, key or token as fixed text, and two definitions that would get the same id in Elsa 4. Check the definitions for those in Elsa 3, fix them and run the migration again."),
        [Elsa3MigrationToolingCodes.RunRefused] = new(PatchDefinition,
            FixedText: "This definition was not applied because the import refused the run; see runFindings.",
            FixedGuidance: "Fix the run finding, then run the migration again."),
        // An Elsa 4 compilation refusal without a code: its own message is the finding's text (#6315, spec Q14).
        [Elsa3MigrationToolingCodes.CompileRefused] = Patch,
        [Elsa3MigrationToolingCodes.ReusableDispatchTargetNotPublished] = Patch,
        [Elsa3MigrationToolingCodes.DispatchTargetNotPublished] = new(PatchDefinition,
            FixedText: "Elsa 4 could not publish this workflow because it dispatches to an unpublished workflow, either directly or through a reusable activity. The reported node identifies the dispatch in the compiled workflow. When the target is part of this run, blockedBy names it. Otherwise it is missing from the export.",
            FixedGuidance: "Fix the definition named under blockedBy, or add the dispatched workflow to the export, then run the migration again. If the dispatch is in a reusable activity, its missing-target warning points to the source step when the target is part of this run."),
    };
}
