using Elsa3.Mapping.Services;
using Elsa.Workflows.Design.Validations.Core.SuspectedSecrets;

namespace Elsa3.Migration.Tooling.Report;

/// <summary>
/// Turns what a run collected into <see cref="MigrationReport"/> (spec 1237 FR-015 to FR-018, data-model.md): category,
/// remedy, component kind and routine mark from the code table, buckets, roots of blocked definitions, the component
/// inventory, the summary and the ordering rules. Every list is ordinal-sorted, so equal input gives an equal report.
/// </summary>
internal static class ReportBuilder
{
    public const string MustFix = "mustFix";
    public const string Reconsider = "reconsider";
    public const string TakeIntoAccount = "takeIntoAccount";
    public const string ConvertAsIs = "convert-as-is";
    public const string ConvertWithAdjustments = "convert-with-adjustments";
    public const string Incompatible = "incompatible";

    /// <summary>
    /// The text in place of a message that can quote a suspected secret or a part of it.
    /// </summary>
    public const string WithheldText = "The message is left out because it can quote the definition's content, and this definition appears to hold a secret (see suspectedSecrets).";

    /// <summary>The guidance that goes with <see cref="WithheldText"/>.</summary>
    public const string WithheldGuidance = "Take the secret out of the Elsa 3 definition and run the migration again to read the message. After a false alarm, look up the code and check the step or property this finding names.";

    private const string BehaviourPrefix = "ELS3-BEHAVIOUR-";

    public static MigrationReport Build(ReportInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var sourceVersions = input.Definitions
            .GroupBy(definition => definition.SourceVersionId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        var secrets = input.SuspectedSecrets.ToLookup(secret => secret.SourceVersionId, StringComparer.Ordinal);
        var definitions = input.Definitions
            .Select(definition => BuildDefinition(WithholdQuotes(definition, secrets[definition.SourceVersionId].ToArray()), sourceVersions))
            .OrderBy(definition => definition.DefinitionId, StringComparer.Ordinal)
            .ThenBy(definition => definition.Version)
            .ThenBy(definition => definition.SourceVersionId, StringComparer.Ordinal)
            .ToArray();

        var runFindings = OrderFindings(input.RunFindings.Select(Classify)).ToArray();
        var inputFindings = input.InputFindings
            .Select(item => new ReportInputFinding(item.File, Classify(item.Finding)))
            .OrderBy(item => item.File, StringComparer.Ordinal)
            .ThenBy(item => item.Finding.Code, StringComparer.Ordinal)
            .ThenBy(item => item.Finding.Path ?? string.Empty, StringComparer.Ordinal)
            .ToArray();

        var allFindings = definitions.SelectMany(definition => definition.Findings)
            .Concat(runFindings)
            .Concat(inputFindings.Select(item => item.Finding))
            .ToArray();

        var byCategory = new ReportCategoryCounts(
            allFindings.Count(finding => finding.Category == MustFix),
            allFindings.Count(finding => finding.Category == Reconsider),
            allFindings.Count(finding => finding.Category == TakeIntoAccount),
            allFindings.Count(finding => finding.Category == MustFix && !IsBlockedByDependency(finding.Code, finding.PublishStoppedHere == true)));

        var notConverted = input.NotConverted
            .OrderBy(item => item.DefinitionId, StringComparer.Ordinal)
            .ThenBy(item => item.Version)
            .ThenBy(item => item.SourceVersionId, StringComparer.Ordinal)
            .ToArray();

        var summary = new ReportSummary(
            definitions.Length,
            definitions.Count(GoesSmoothly),
            definitions.Count(definition => definition.Published),
            definitions.Count(definition => definition.ExportedTo is not null),
            definitions.Count(definition => definition.BlockedBy.Count > 0),
            notConverted.Length,
            byCategory,
            new ReportBucketCounts(
                definitions.Count(definition => definition.Bucket == ConvertAsIs),
                definitions.Count(definition => definition.Bucket == ConvertWithAdjustments),
                definitions.Count(definition => definition.Bucket == Incompatible)));

        return new MigrationReport(
            MigrationReport.CurrentSchemaVersion,
            new ReportTool(MigrationReport.ToolName, input.ToolVersion),
            input.Command,
            byCategory.MustFix + byCategory.Reconsider > 0 ? 1 : 0,
            Redacted: true,
            new ReportOptions(input.AllVersions, input.SourceTimeZone, input.SourceHttpTimeout, input.AlsoAsWorkflow is { Count: > 0 } ids ? ids : null),
            summary,
            BuildComponents(definitions),
            definitions,
            notConverted,
            input.MissingTargets
                .Select(target => new ReportMissingTarget(target.DefinitionId, target.ReferencedBy.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()))
                .OrderBy(target => target.DefinitionId, StringComparer.Ordinal)
                .ToArray(),
            runFindings,
            inputFindings,
            new ReportRun(
                input.Features.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
                input.SettingKeys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
                input.PersistenceOverridden),
            new ReportSuspectedSecrets(input.SuspectedSecrets
                // The same version twice in the export gives the same findings twice.
                .Distinct()
                .OrderBy(secret => secret.DefinitionId, StringComparer.Ordinal)
                .ThenBy(secret => secret.Version)
                .ThenBy(secret => secret.SourceVersionId, StringComparer.Ordinal)
                .ThenBy(secret => secret.Path, StringComparer.Ordinal)
                .ThenBy(secret => secret.Kind, StringComparer.Ordinal)
                .ThenBy(secret => secret.Name, StringComparer.Ordinal)
                .ToArray()))
        {
            ComputedTargets = input.ComputedTargets.Count == 0
                ? null
                : input.ComputedTargets
                    .Distinct()
                    .OrderBy(target => target.DefinitionId, StringComparer.Ordinal)
                    .ThenBy(target => target.NodeId, StringComparer.Ordinal)
                    .ToArray()
        };
    }

    /// <summary>A definition goes smoothly when every finding it carries is routine (FR-015).</summary>
    public static bool GoesSmoothly(ReportDefinition definition) => definition.Findings.All(finding => finding.Routine == true);

    /// <summary>The category of a finding (FR-015).</summary>
    public static string Categorize(string code, FindingSeverity severity) => severity switch
    {
        FindingSeverity.Error => MustFix,
        FindingSeverity.Warning when code.StartsWith(BehaviourPrefix, StringComparison.Ordinal) => Reconsider,
        _ => TakeIntoAccount
    };

    /// <summary>The bucket of a definition's findings (FR-017).</summary>
    public static string Bucket(IReadOnlyCollection<ReportFinding> findings)
    {
        if (findings.Any(finding => finding.Remedy == RemedyName(Elsa3MigrationRemedy.None)))
            return Incompatible;

        return findings.Any(finding => finding.Category is MustFix or Reconsider) ? ConvertWithAdjustments : ConvertAsIs;
    }

    /// <summary>Classifies one collected finding through the code table.</summary>
    public static ReportFinding Classify(CollectedFinding finding)
    {
        var entry = Elsa3MigrationCodeTable.Get(finding.Code);
        var category = Categorize(finding.Code, finding.Severity);
        var componentKind = entry.ComponentKind is { } kind && finding.ComponentName is not null ? KindName(kind) : null;
        // Elsa 4's own publish message says why, so it wins over a fixed text (#6315, Q14).
        var useFixedText = entry.FixedText is not null && !finding.Elsa4Message;

        return new ReportFinding(
            finding.Code,
            SeverityName(finding.Severity),
            category,
            category == MustFix ? RemedyName(entry.Remedy) : null,
            componentKind,
            componentKind is null ? null : finding.ComponentName,
            StageName(finding.Stage),
            // Elsa 4's own publish diagnostic may point into the Elsa 4 draft; that pointer is not a path in the source.
            finding.Elsa4Message ? finding.Path : SourcePath(finding.Path),
            finding.NodeId,
            useFixedText ? entry.FixedText! : finding.Message,
            useFixedText ? entry.FixedGuidance ?? string.Empty
                : finding.Guidance ?? (finding.Elsa4Message ? entry.FixedGuidance : null) ?? string.Empty,
            finding.PublishStoppedHere ? true : null,
            entry.Routine ? true : null);
    }

    public static string RemedyName(Elsa3MigrationRemedy remedy) => remedy switch
    {
        Elsa3MigrationRemedy.PatchDefinition => "patch-definition",
        Elsa3MigrationRemedy.BuildComponent => "build-component",
        Elsa3MigrationRemedy.None => "none",
        _ => throw new ArgumentOutOfRangeException(nameof(remedy), remedy, null)
    };

    public static string KindName(Elsa3MigrationComponentKind kind) => kind switch
    {
        Elsa3MigrationComponentKind.Activity => "activity",
        Elsa3MigrationComponentKind.JavaScriptFunction => "javascript-function",
        Elsa3MigrationComponentKind.VariableType => "variable-type",
        Elsa3MigrationComponentKind.StorageDriver => "storage-driver",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    private static string SeverityName(FindingSeverity severity) => severity switch
    {
        FindingSeverity.Error => "error",
        FindingSeverity.Warning => "warning",
        FindingSeverity.Info => "info",
        _ => throw new ArgumentOutOfRangeException(nameof(severity), severity, null)
    };

    private static string StageName(FindingStage stage) => stage switch
    {
        FindingStage.Input => "input",
        FindingStage.Conversion => "conversion",
        FindingStage.Import => "import",
        FindingStage.Publish => "publish",
        _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, null)
    };

    /// <summary>
    /// Elsa 4's own message can quote a part of a script, such as the word a parser stopped at. The converter's messages
    /// quote names only, but in a field for a credential an undeclared name is the credential, typed as a script by mistake.
    /// </summary>
    private static CollectedDefinition WithholdQuotes(CollectedDefinition definition, ReportSuspectedSecret[] secrets)
    {
        if (secrets.Length == 0)
            return definition;

        return definition with
        {
            Findings = definition.Findings
                .Select(finding => finding.Elsa4Message || IsUndeclaredNameInCredentialField(finding)
                    ? finding with { Message = WithheldText, Guidance = WithheldGuidance, ComponentName = null }
                    : finding)
                .ToArray()
        };

        bool IsUndeclaredNameInCredentialField(CollectedFinding finding) =>
            finding.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing
            && secrets.Any(secret => SuspectedSecretSearch.IsCredentialName(secret.Field) && IsWithin(SourcePath(finding.Path), secret.Path));

        static bool IsWithin(string? path, string field) => path?.StartsWith(field, StringComparison.Ordinal) == true && path[field.Length..] is "" or ['.' or '[', ..];
    }

    private static ReportDefinition BuildDefinition(CollectedDefinition definition, IReadOnlyDictionary<string, CollectedDefinition> sourceVersions)
    {
        var findings = OrderFindings(definition.Findings.Select(Classify)).ToArray();
        return new ReportDefinition(
            definition.DefinitionId,
            definition.Name,
            definition.Version,
            definition.SourceVersionId,
            definition.IsReusable,
            Bucket(findings),
            RootsOf(definition, sourceVersions),
            definition.BlockedBy.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
            definition.Published,
            definition.ExportedTo,
            findings);
    }

    /// <summary>
    /// The root refused definitions behind a blocked one: those reached through any chain of <c>BlockedBy</c> links that
    /// are not blocked themselves (FR-017). A link to a version outside the report is a root as well.
    /// </summary>
    private static string[] RootsOf(CollectedDefinition definition, IReadOnlyDictionary<string, CollectedDefinition> sourceVersions)
    {
        var roots = new SortedSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal) { definition.SourceVersionId };
        var pending = new Stack<string>(definition.BlockedBy);

        while (pending.TryPop(out var sourceVersionId))
        {
            if (!visited.Add(sourceVersionId))
                continue;

            if (sourceVersions.TryGetValue(sourceVersionId, out var blocker) && blocker.BlockedBy.Count > 0)
            {
                // A blocker that is itself blocked is a root only when it was also refused for a finding of its own.
                if (HasOwnError(blocker))
                    roots.Add(sourceVersionId);
                foreach (var next in blocker.BlockedBy)
                    pending.Push(next);
            }
            else
            {
                roots.Add(sourceVersionId);
            }
        }

        return [.. roots];
    }

    /// <summary>An error other than being blocked by a dependency, at import or at publish.</summary>
    private static bool HasOwnError(CollectedDefinition definition) => definition.Findings.Any(finding =>
        finding.Severity == FindingSeverity.Error && !IsBlockedByDependency(finding.Code, finding.PublishStoppedHere));

    /// <summary>A finding that only says a definition this one depends on was not published: nothing to edit here.</summary>
    private static bool IsBlockedByDependency(string code, bool publishStoppedHere) =>
        string.Equals(code, Elsa3.Activities.Design.Import.Reconciliation.Models.Elsa3ReconciliationDiagnosticCodes.BlockedByDependency, StringComparison.Ordinal)
        || string.Equals(code, Elsa3.Activities.Design.Import.Models.ReusableActivityImportDiagnosticCodes.DependencyNotPublished, StringComparison.Ordinal)
        // A dispatch target the run did not publish is a dependency; publish stopped at it, not here. One outside the
        // run stopped publish here, so it is an error of this definition's own.
        || string.Equals(code, Elsa3MigrationToolingCodes.DispatchTargetNotPublished, StringComparison.Ordinal) && !publishStoppedHere;

    /// <summary>
    /// One notation for where a finding is: the import and publish stages give a JSON pointer (<c>/root/activities/3</c>),
    /// conversion a path from the definition's root (<c>$.root.activities[3]</c>). The report writes the second for both.
    /// </summary>
    internal static string? SourcePath(string? path)
    {
        if (path is null || !path.StartsWith('/'))
            return path;

        var text = new System.Text.StringBuilder("$");
        foreach (var segment in path.Split('/').Skip(1))
        {
            var name = segment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            if (name.Length > 0 && name.All(char.IsAsciiDigit))
                text.Append('[').Append(name).Append(']');
            else if (name.Length > 0 && name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_'))
                text.Append('.').Append(name);
            else
                text.Append("['").Append(name.Replace("'", "\\'", StringComparison.Ordinal)).Append("']");
        }

        return text.ToString();
    }

    private static IEnumerable<ReportFinding> OrderFindings(IEnumerable<ReportFinding> findings) => findings
        .OrderBy(finding => finding.Stage, StringComparer.Ordinal)
        .ThenBy(finding => finding.Path ?? string.Empty, StringComparer.Ordinal)
        .ThenBy(finding => finding.Code, StringComparer.Ordinal)
        .ThenBy(finding => finding.NodeId ?? string.Empty, StringComparer.Ordinal)
        .ThenBy(finding => finding.ComponentName ?? string.Empty, StringComparer.Ordinal)
        .ThenBy(finding => finding.Message, StringComparer.Ordinal)
        .ThenBy(finding => finding.Guidance, StringComparer.Ordinal);

    private static ReportComponent[] BuildComponents(IEnumerable<ReportDefinition> definitions) => definitions
        .SelectMany(definition => definition.Findings
            .Where(finding => finding.ComponentKind is not null)
            .Select(finding => (Kind: finding.ComponentKind!, Name: finding.ComponentName!, definition.DefinitionId)))
        .GroupBy(usage => (usage.Kind, usage.Name))
        .Select(group => new ReportComponent(
            group.Key.Kind,
            group.Key.Name,
            group.Select(usage => usage.DefinitionId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
            group.Count()))
        .OrderBy(component => component.Kind, StringComparer.Ordinal)
        .ThenBy(component => component.Name, StringComparer.Ordinal)
        .ToArray();
}
