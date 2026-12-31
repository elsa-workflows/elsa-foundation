using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.AI.Core;
using Elsa.AI.Workflows.Drafts;
using Elsa.AI.Workflows.Versions;

namespace Elsa.AI.Workflows.Editing;

/// <param name="Arguments">The batch the editor applies, with every reference resolved to an exact node.</param>
/// <param name="Preview">What the user reviews.</param>
/// <param name="Risk">The highest risk of any operation.</param>
internal sealed record WorkflowPreparedBatch(JsonElement Arguments, JsonElement Preview, AssistantRisk Risk);

/// <summary>
/// Checks a batch against the open draft and the activity catalog and turns it into what the editor applies. Nothing here guesses: an
/// unknown or ambiguous target, an activity the catalog does not offer, an undeclared input or a credential in plain text refuses the
/// whole batch.
/// </summary>
internal sealed class WorkflowBatchPreparation
{
    /// <summary>Above this many operations the review calls the batch high-complexity. It is never split.</summary>
    public const int ComplexityLimit = 16;

    private static readonly JsonSerializerOptions JsonOptions = new(Elsa.Serialization.Core.JsonBaseline.Options);

    private readonly WorkflowAssistantSnapshot _snapshot;
    private readonly IReadOnlyList<ActivityAuthoringCatalogEntry> _entries;
    private readonly WorkflowBatchDraft _draft;
    private bool _rootInstalled;

    private WorkflowBatchPreparation(WorkflowAssistantSnapshot snapshot, IEnumerable<WorkflowAssistantNode> structure, IReadOnlyList<ActivityAuthoringCatalogEntry> entries)
    {
        _snapshot = snapshot;
        _entries = entries;
        _draft = new(structure, snapshot, entries);
    }

    /// <summary>Whether an operation can only be checked against the catalog: a new activity, a declared input or the start setting.</summary>
    public static bool NeedsCatalog(IEnumerable<WorkflowBatchOperation> operations) =>
        operations.Any(operation => operation is WorkflowBatchAdd or WorkflowBatchSetProperty or WorkflowBatchUpdate { CanStartWorkflow: not null });

    /// <param name="catalog">Null only when <see cref="NeedsCatalog"/> is false.</param>
    /// <exception cref="WorkflowBatchRefusedException">An operation can't be applied as asked.</exception>
    public static WorkflowPreparedBatch Prepare(IReadOnlyList<WorkflowBatchOperation> operations, WorkflowAssistantSnapshot snapshot, WorkflowActivityCatalog.Read? catalog)
    {
        if (snapshot.WorkingState != "draft")
            throw new WorkflowBatchRefusedException(WorkflowBatchRefusedException.NotEditable, "The open workflow is a published or historical version, not the editable working draft, so it cannot be changed. Offer to work on the current draft instead; nothing was retargeted.", 409);
        if (snapshot.Structure is null)
            throw new WorkflowBatchRefusedException(WorkflowBatchRefusedException.StructureRequired, "The editor did not disclose the workflow's structure (scope paths and slots), so no batch can be prepared against it.", 409);
        if (catalog is { Status: not WorkflowActivityCatalog.Status.Available } && NeedsCatalog(operations))
            throw catalog.Status == WorkflowActivityCatalog.Status.Denied
                ? new WorkflowBatchRefusedException(WorkflowBatchRefusedException.ClarificationRequired, "The activity design catalog is not visible to you in this tenant, so no new activity or declared input can be confirmed. Ask for a change that only moves, connects, disconnects, renames or removes existing activities.", 422)
                : new WorkflowBatchRefusedException(ActivityAuthoringCatalogUnavailableException.UnavailableCode, "The activity design catalog could not be read, so new activities and declared inputs cannot be confirmed now.", 503);
        return new WorkflowBatchPreparation(snapshot, snapshot.Structure.Values, catalog?.Entries ?? []).Prepare(operations);
    }

    private WorkflowPreparedBatch Prepare(IEnumerable<WorkflowBatchOperation> operations)
    {
        var frozen = operations.Select(Freeze).ToList();
        if (_draft.FindPendingRoot() is { } pending)
            throw WorkflowBatchRefusedException.Reference(pending, $"'{pending.Ref}' is added at the root scope, but no set-root installs it. Every root-scope add needs a set-root.");

        var highComplexity = frozen.Count > ComplexityLimit;
        var risk = frozen.Max(item => item.Risk);
        var arguments = new JsonObject
        {
            ["schemaVersion"] = WorkflowApplyOperationBatchTool.SchemaVersion,
            ["highComplexity"] = highComplexity,
            ["risk"] = RiskName(risk),
            ["operations"] = new JsonArray(frozen.Select(item => (JsonNode)item.Json.DeepClone()).ToArray())
        };
        // A template batch names its template and the persisted template revision it is based on, never a definition.
        var preview = _snapshot.IsTemplate
            ? new JsonObject { ["templateId"] = _snapshot.Target.ResourceId, ["templateRevision"] = _snapshot.TemplateRevision }
            : new JsonObject { ["workflowDefinitionId"] = _snapshot.Target.ResourceId, ["draftId"] = _snapshot.DraftId };
        foreach (var (name, value) in new JsonObject
        {
            ["revision"] = _snapshot.Target.Revision,
            ["risk"] = RiskName(risk),
            ["highComplexity"] = highComplexity,
            ["complexityLimit"] = ComplexityLimit,
            ["operationCount"] = frozen.Count,
            ["operations"] = new JsonArray(frozen.Select(item => (JsonNode)new JsonObject
            {
                ["index"] = item.Index, ["kind"] = item.Kind, ["nodeId"] = item.NodeId, ["risk"] = RiskName(item.Risk),
                ["reasons"] = new JsonArray(item.Reasons.Select(reason => (JsonNode)JsonValue.Create(reason)!).ToArray()), ["summary"] = item.Summary
            }).ToArray()),
            ["clears"] = new JsonArray("testRunResult"),
            ["summary"] = (highComplexity ? $"A high-complexity batch of {frozen.Count} operations (above the declared limit of {ComplexityLimit}); it is applied whole or not at all. " : "")
                + "Applies these operations together to the unsaved working draft as one designer-history step. The last test-run result is cleared and Undo does not restore it. Saving and publishing remain explicit."
        }) preview[name] = value?.DeepClone();
        return new(JsonSerializer.SerializeToElement(arguments, JsonOptions), JsonSerializer.SerializeToElement(preview, JsonOptions), risk);
    }

    private FrozenOperation Freeze(WorkflowBatchOperation operation) => operation switch
    {
        WorkflowBatchAdd add => Add(add),
        WorkflowBatchSetRoot setRoot => SetRoot(setRoot),
        WorkflowBatchPosition position => Position(position),
        WorkflowBatchSetProperty property => SetProperty(property),
        WorkflowBatchUpdate update => Update(update),
        WorkflowBatchRemove remove => Remove(remove),
        WorkflowBatchConnect connect => Connect(connect),
        WorkflowBatchDisconnect disconnect => Disconnect(disconnect),
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation.Kind, null)
    };

    private FrozenOperation Add(WorkflowBatchAdd add)
    {
        if (_draft.IsTaken(add.Ref))
            throw WorkflowBatchRefusedException.Reference(add, $"'ref' '{add.Ref}' is already a node id or ref; a new activity never reuses an existing or removed id.");
        var matches = _entries.Where(entry => entry.ActivityTypeKey == add.ActivityTypeKey && entry.Version == add.Version).ToArray();
        if (matches.Length == 0)
        {
            var versions = _entries.Where(entry => entry.ActivityTypeKey == add.ActivityTypeKey).Select(entry => entry.Version).Distinct().Take(8).ToArray();
            throw WorkflowBatchRefusedException.Clarify(add, $"the activity type '{add.ActivityTypeKey}' version '{add.Version}' is not in the activity design catalog for this actor and tenant, so it cannot be added. "
                + (versions.Length > 0 ? $"Installed versions of that type: {string.Join(", ", versions)}." : "No version of that type is installed or visible.")
                + " Ask the user which installed activity to use; never substitute one.");
        }
        if (matches.Length > 1)
            throw WorkflowBatchRefusedException.Clarify(add, $"the activity type '{add.ActivityTypeKey}' version '{add.Version}' names {matches.Length} catalog entries ({string.Join(", ", matches.Take(4).Select(entry => entry.ActivityVersionId))}). Ask the user which one is meant.");
        var entry = matches[0];
        if (!entry.Available)
            throw WorkflowBatchRefusedException.Clarify(add, $"'{entry.DisplayName}' ({entry.ActivityTypeKey} {entry.Version}) is installed but cannot be added here: {(entry.AvailabilityReason ?? "the activity availability policy excludes it").TrimEnd('.')}. Existing activities of this type stay editable. Ask the user which available activity to use.");
        string? parentId = null;
        if (add.ScopePath.Count == 0)
        {
            if (add.Slot != "root")
                throw WorkflowBatchRefusedException.Schema(add, "An empty 'scopePath' adds a root candidate and requires 'slot': 'root'.");
        }
        else
        {
            var container = _draft.ResolveScope(add);
            parentId = container.Id;
            // The catalog does not disclose a new activity's slots, so nothing is added into an activity this batch
            // adds: its slots could not be confirmed before review. A following batch can fill it.
            if (container.Added)
                throw WorkflowBatchRefusedException.Reference(add, $"'{container.Id}' is added by this batch, so its slots cannot be confirmed yet; add activities into it in a following batch.");
            var slot = container.Slots.FirstOrDefault(item => item.Id == add.Slot);
            if (slot is null)
                throw WorkflowBatchRefusedException.Clarify(add, $"'{container.Label}' has no slot '{add.Slot}'. Its slots: {SlotList(container)}.");
            if (slot.Mode == "bpmn")
                throw WorkflowBatchRefusedException.Reference(add, $"the slot '{add.Slot}' of {container.Label} is a BPMN scope, which an Operation Batch does not change.");
            if (slot.Cardinality == "single" && _draft.IsOccupied(container.Id, add.Slot))
                throw WorkflowBatchRefusedException.Reference(add, $"the slot '{add.Slot}' of '{container.Label}' holds a single activity and is occupied. Remove that activity first.");
        }
        _draft.Add(add, entry, parentId);
        var json = Op(add, AssistantRisk.ReviewRequired);
        json["nodeId"] = add.Ref;
        json["activityVersionId"] = entry.ActivityVersionId;
        json["activityTypeKey"] = entry.ActivityTypeKey;
        json["version"] = entry.Version;
        json["scopePath"] = new JsonArray(add.ScopePath.Select(segment => (JsonNode)JsonValue.Create(segment)!).ToArray());
        json["slot"] = add.Slot;
        json["position"] = add.Position is { } point ? new JsonObject { ["x"] = point.X, ["y"] = point.Y } : null;
        var where = parentId is null ? "as a root candidate" : $"into {_draft.ScopePath(parentId)} / {add.Slot}";
        return new(add.Index, add.Kind, add.Ref, AssistantRisk.ReviewRequired, json, $"Add {entry.DisplayName} ({entry.ActivityTypeKey} {entry.Version}) as '{add.Ref}' {where}.", ["ordinary-edit"]);
    }

    private FrozenOperation SetRoot(WorkflowBatchSetRoot setRoot)
    {
        // One root per batch: a second set-root would replace the root the first one installed.
        if (_rootInstalled)
            throw WorkflowBatchRefusedException.Reference(setRoot, "a batch installs at most one root.");
        if (setRoot.Activity.Ref is not { } reference || !_draft.IsPendingRoot(reference))
            throw WorkflowBatchRefusedException.Reference(setRoot, "set-root takes the 'ref' of an earlier add with an empty 'scopePath' and 'slot': 'root'. An existing activity is never moved to the root.");
        _rootInstalled = true;
        var replaces = _draft.InstallRoot(reference);
        var risk = replaces ? AssistantRisk.Destructive : AssistantRisk.ReviewRequired;
        var json = Op(setRoot, risk);
        json["nodeId"] = reference;
        json["replacesRoot"] = replaces;
        return new(setRoot.Index, setRoot.Kind, reference, risk, json,
            replaces ? $"Make '{reference}' the root, replacing the current root and every activity in it." : $"Make '{reference}' the root.",
            replaces ? ["destructive", "replaces-root"] : ["ordinary-edit"]);
    }

    private FrozenOperation Position(WorkflowBatchPosition position)
    {
        var node = _draft.Resolve(position, position.Activity);
        var json = Op(position, AssistantRisk.ReviewRequired);
        json["nodeId"] = node.Id;
        json["x"] = position.X;
        json["y"] = position.Y;
        return new(position.Index, position.Kind, node.Id, AssistantRisk.ReviewRequired, json,
            $"Move {node.Label} to ({Format(position.X)}, {Format(position.Y)}).", ["ordinary-edit"]);
    }

    private FrozenOperation SetProperty(WorkflowBatchSetProperty property)
    {
        var node = _draft.Resolve(property, property.Activity);
        if (node.Entry is not { } entry)
            throw WorkflowBatchRefusedException.Clarify(property, $"the activity version '{node.ActivityVersionId}' of {node.Label} is not in the activity design catalog, so its declared inputs are unknown and no property can be set. Ask the user before changing it.");
        var input = entry.Inputs.FirstOrDefault(item => item.ReferenceKey == property.Property)
            ?? entry.Inputs.FirstOrDefault(item => item.Name == property.Property);
        if (input is null)
            throw WorkflowBatchRefusedException.Clarify(property, $"'{entry.DisplayName}' ({entry.ActivityTypeKey} {entry.Version}) declares no input '{property.Property}'. Declared inputs: {InputList(entry)}. Ask the user which input is meant; never guess.");
        JsonObject value;
        string summary;
        if (property.Literal is { } literal)
        {
            if (input.IsCredential)
            {
                var visible = _snapshot.SecretReferences.Take(8).Select(item => $"'{item.Name}'").ToArray();
                throw new WorkflowBatchRefusedException(WorkflowBatchRefusedException.CredentialLiteral, $"Operation {property.Index} (set-property): '{input.Name}' of {node.Label} is a credential input, so a literal value is refused. Offer to bind a Secret Reference the user can see instead"
                    + (visible.Length > 0 ? $": {string.Join(", ", visible)}." : "; none is visible in this context, so ask the user to choose one with the secret picker."), 422);
            }
            value = new JsonObject { ["literal"] = JsonNode.Parse(literal.GetRawText()) };
            summary = $"Set {input.Name} of {node.Label} to a literal {LiteralKind(literal)}.";
        }
        else
        {
            var secret = property.Secret!;
            var match = _snapshot.SecretReferences.FirstOrDefault(item => item.Name == secret.Name
                && (secret.TypeName is null || item.TypeName == secret.TypeName) && (secret.Scope is null || item.Scope == secret.Scope));
            if (match is null)
                throw WorkflowBatchRefusedException.Clarify(property, $"the Secret Reference '{secret.Name}' is not visible in this context. Ask the user to choose one with the secret picker; no Secret value is ever read or set.");
            value = new JsonObject { ["secretReference"] = new JsonObject { ["name"] = match.Name, ["typeName"] = match.TypeName, ["scope"] = match.Scope } };
            summary = $"Bind {input.Name} of {node.Label} to the Secret Reference '{match.Name}'.";
        }
        var json = Op(property, AssistantRisk.ReviewRequired);
        json["nodeId"] = node.Id;
        json["property"] = input.ReferenceKey;
        json["inputName"] = input.Name;
        json["typeName"] = input.Type;
        json["value"] = value;
        return new(property.Index, property.Kind, node.Id, AssistantRisk.ReviewRequired, json, summary, ["ordinary-edit"]);
    }

    private FrozenOperation Update(WorkflowBatchUpdate update)
    {
        var node = _draft.Resolve(update, update.Activity);
        string? startInput = null;
        if (update.CanStartWorkflow is not null)
        {
            if (node.Entry is not { } entry)
                throw WorkflowBatchRefusedException.Clarify(update, $"the activity version '{node.ActivityVersionId}' of {node.Label} is not in the activity design catalog, so whether it can start a workflow is unknown.");
            var input = entry.Inputs.FirstOrDefault(item => string.Equals(item.ReferenceKey, "CanStartWorkflow", StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Name, "CanStartWorkflow", StringComparison.OrdinalIgnoreCase));
            if (input is null)
                throw WorkflowBatchRefusedException.Clarify(update, $"'{entry.DisplayName}' declares no CanStartWorkflow input, so it cannot be marked as able to start a workflow.");
            startInput = input.ReferenceKey;
        }
        var fields = new JsonObject();
        if (update.DisplayName is not null) fields["displayName"] = update.DisplayName;
        if (update.Description is not null) fields["description"] = update.Description;
        if (update.CanStartWorkflow is { } canStart) fields["canStartWorkflow"] = canStart;
        var json = Op(update, AssistantRisk.ReviewRequired);
        json["nodeId"] = node.Id;
        json["fields"] = fields;
        json["startInput"] = startInput;
        var changed = string.Join(", ", fields.Select(field => field.Key));
        return new(update.Index, update.Kind, node.Id, AssistantRisk.ReviewRequired, json, $"Update {changed} of {node.Label}.", ["ordinary-edit"]);
    }

    private FrozenOperation Remove(WorkflowBatchRemove remove)
    {
        if (remove.Activity.Ref is not null)
            throw WorkflowBatchRefusedException.Reference(remove, "an activity added in the same batch cannot be removed by it; leave its add out instead.");
        var node = _draft.Resolve(remove, remove.Activity);
        if (node.ParentId is null)
            throw WorkflowBatchRefusedException.Reference(remove, "the root cannot be removed. Add a new root candidate and install it with set-root instead.");
        if (_draft.Get(node.ParentId).Slots.FirstOrDefault(slot => slot.Id == node.Slot)?.Mode == "bpmn")
            throw WorkflowBatchRefusedException.Reference(remove, $"{node.Label} is in a BPMN scope, which an Operation Batch does not change.");
        var nested = _draft.Remove(node.Id);
        var json = Op(remove, AssistantRisk.Destructive);
        json["nodeId"] = node.Id;
        return new(remove.Index, remove.Kind, node.Id, AssistantRisk.Destructive, json,
            $"Remove {node.Label} from {_draft.ScopePath(node.ParentId)}" + (nested > 0 ? $", with the {nested} activit{(nested == 1 ? "y" : "ies")} inside it." : ".") + " Its connections are removed too.",
            ["destructive"]);
    }

    private FrozenOperation Connect(WorkflowBatchConnect connect)
    {
        var source = _draft.Resolve(connect, connect.Source);
        var target = _draft.Resolve(connect, connect.Target);
        if (source.Id == target.Id) throw WorkflowBatchRefusedException.Reference(connect, "an activity cannot be connected to itself.");
        if (source.ParentId is null || source.ParentId != target.ParentId || source.Slot != target.Slot)
            throw WorkflowBatchRefusedException.Reference(connect, $"{source.Label} and {target.Label} are not in the same flowchart scope ({_draft.ScopePath(source.ParentId)} vs {_draft.ScopePath(target.ParentId)}).");
        var owner = _draft.Get(source.ParentId);
        if (owner.Added)
            throw WorkflowBatchRefusedException.Reference(connect, $"'{owner.Id}' is added by this batch, so whether it is a flowchart cannot be confirmed yet; connect its activities in a following batch.");
        if (owner.Slots.FirstOrDefault(slot => slot.Id == source.Slot)?.Mode != "flowchart")
            throw WorkflowBatchRefusedException.Reference(connect, $"the slot '{source.Slot}' of {owner.Label} is not a flowchart, so it has no connections.");
        var port = WorkflowVersionStructure.NormalizePort(connect.SourcePort);
        if (_draft.Connections.Any(edge => edge.Source == source.Id && edge.Target == target.Id && edge.SourcePort == port))
            throw WorkflowBatchRefusedException.Reference(connect, $"{source.Label} is already connected to {target.Label} from '{port}'.");
        _draft.Connections.Add(new(source.Id, target.Id, port));
        var json = Op(connect, AssistantRisk.ReviewRequired);
        json["source"] = source.Id;
        json["target"] = target.Id;
        json["sourcePort"] = port;
        json["targetPort"] = connect.TargetPort;
        json["scopeOwnerId"] = owner.Id;
        json["slot"] = source.Slot;
        return new(connect.Index, connect.Kind, source.Id, AssistantRisk.ReviewRequired, json, $"Connect {source.Label} ('{port}') to {target.Label}.", ["ordinary-edit"]);
    }

    private FrozenOperation Disconnect(WorkflowBatchDisconnect disconnect)
    {
        var source = _draft.Resolve(disconnect, disconnect.Source);
        var target = _draft.Resolve(disconnect, disconnect.Target);
        var matches = _draft.Connections.Where(edge => edge.Source == source.Id && edge.Target == target.Id
            && (disconnect.SourcePort is null || edge.SourcePort == WorkflowVersionStructure.NormalizePort(disconnect.SourcePort))).ToArray();
        if (matches.Length == 0)
            throw WorkflowBatchRefusedException.Reference(disconnect, $"{source.Label} is not connected to {target.Label}" + (disconnect.SourcePort is null ? "." : $" from '{disconnect.SourcePort}'."));
        if (matches.Length > 1)
            throw WorkflowBatchRefusedException.Clarify(disconnect, $"{source.Label} is connected to {target.Label} from {matches.Length} ports ({string.Join(", ", matches.Select(edge => $"'{edge.SourcePort}'"))}). Ask which connection is meant.");
        _draft.Connections.Remove(matches[0]);
        var json = Op(disconnect, AssistantRisk.Destructive);
        json["source"] = source.Id;
        json["target"] = target.Id;
        json["sourcePort"] = matches[0].SourcePort;
        return new(disconnect.Index, disconnect.Kind, source.Id, AssistantRisk.Destructive, json,
            $"Disconnect {source.Label} ('{matches[0].SourcePort}') from {target.Label}.", ["destructive"]);
    }

    private static JsonObject Op(WorkflowBatchOperation operation, AssistantRisk risk) =>
        new() { ["index"] = operation.Index, ["kind"] = operation.Kind, ["risk"] = RiskName(risk) };

    private static string RiskName(AssistantRisk risk) => risk switch
    {
        AssistantRisk.ReadOnly => "readOnly",
        AssistantRisk.ReviewRequired => "reviewRequired",
        AssistantRisk.Destructive => "destructive",
        _ => "admin"
    };

    private static string SlotList(WorkflowBatchNode node) => node.Slots.Count > 0 ? string.Join(", ", node.Slots.Select(slot => $"'{slot.Id}' ({slot.Mode}, {slot.Cardinality})")) : "none";
    private static string InputList(ActivityAuthoringCatalogEntry entry) =>
        entry.Inputs.Count == 0 ? "none" : string.Join(", ", entry.Inputs.Take(24).Select(input => $"'{input.ReferenceKey}'" + (input.IsCredential ? " (credential)" : "")));
    private static string LiteralKind(JsonElement literal) => literal.ValueKind switch
    {
        JsonValueKind.String => "text value",
        JsonValueKind.Number => "number",
        _ => "boolean"
    };
    private static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>One checked operation: what the editor applies and what the review shows.</summary>
    /// <param name="NodeId">The activity it is about.</param>
    private sealed record FrozenOperation(int Index, string Kind, string NodeId, AssistantRisk Risk, JsonObject Json, string Summary, IReadOnlyList<string> Reasons);
}
