using System.Text;
using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Serialization.Core;
using Elsa3.Mapping.Conversion;
using Elsa3.Models;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.ActivityMap.Rewrites;

/// <summary>
/// BulkDispatchWorkflows (spec 1242 plan §3). The Elsa 4 activity holds one authored DispatchWorkflow in its
/// <c>Dispatch</c> slot; this rewrite generates it, with id <c>{elsa3NodeId}.dispatch</c>, from the Elsa 3 dispatch
/// members, and adds the <c>ChildCompleted</c> and <c>ChildFaulted</c> branches as slot children. The generated node is a
/// ready-made plan, so it is not normalized through the Elsa 3 DispatchWorkflow entry: that entry's member rules are
/// mirrored here (FR-011), except the wait, which defaults to true (FR-013).
/// <para>
/// A target chosen by an expression (spec 1255 FR-021) is carried to the generated node. The conversion then cannot
/// read the inputs the chosen workflow declares, so the per-item inputs are every member of the item, unfiltered.
/// </para>
/// </summary>
internal sealed class Elsa3BulkDispatchChildRewrite : IElsa3NodeRewrite
{
    private const string DispatchWorkflowTypeKey = "Elsa.Activities.DispatchWorkflow.Runtime.Activities.DispatchWorkflow";
    private const string DispatchSlot = "BulkDispatchWorkflows.Dispatch";
    private const string ChildCompletedSlot = "BulkDispatchWorkflows.ChildCompleted";
    private const string ChildFaultedSlot = "BulkDispatchWorkflows.ChildFaulted";
    private const string CurrentItem = "currentItem";
    private const string DefaultItemKey = "Item";

    private static readonly JsonElement JsonNull = JsonSerializer.SerializeToElement<object?>(null, JsonBaseline.Options);

    public Elsa3NodeRewriteKind Kind => Elsa3NodeRewriteKind.BulkDispatchChild;

    public async ValueTask ApplyAsync(Elsa3RewriteContext context, CancellationToken cancellationToken)
    {
        var bulk = context.Activity;
        var bulkId = Elsa3ConversionDiagnostics.NodeId(bulk);

        CheckItems(context);
        CheckRemoved(context, "StartNewTrace", "false");
        CheckRemoved(context, "ChannelName", null);
        var targetId = TargetId(context, out var computedTarget);
        var wait = Wait(context, out var waitValue);
        var itemKey = ItemKey(context);
        var declared = targetId is null ? null : Declared(context, targetId);
        var fixedInputs = StaticInputs(context, targetId, declared);

        var resolution = await context.Resolver.ResolveCatalogTypeKeyAsync(DispatchWorkflowTypeKey, cancellationToken);
        if (resolution.Failure is { } failure)
        {
            context.Error(failure.Code, failure.Message, failure.Guidance);
            return;
        }

        var dispatchType = resolution.Activity!;
        var childId = $"{bulkId}.dispatch";
        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var sourceNames = new Dictionary<string, string>(StringComparer.Ordinal);
        if (targetId is not null && context.TryGetProperty("WorkflowDefinitionId", out var targetProperty, out var target))
            Set("WorkflowDefinitionId", targetProperty, Elsa3TypedValues.WithLiteral(Normalize(target), targetId)); // the trimmed id the lookup used
        else if (computedTarget is { } computed)
            Set("WorkflowDefinitionId", context.Plan.SourceName(bulk, "WorkflowDefinitionId"), computed); // lowered with the node's other scripts
        if (context.TryGetProperty("CorrelationIdFunction", out var correlationProperty, out var correlation) &&
            Normalize(correlation) is { ValueKind: not JsonValueKind.Null } correlationValue && Elsa3TypedValues.IsBound(correlationValue))
            Set("CorrelationId", correlationProperty, correlationValue);
        if (waitValue is { } waitElement)
            Set("WaitForCompletion", Elsa3ConversionDiagnostics.JsonName("WaitForCompletion"), waitElement);
        if (declared is not null && fixedInputs is not null && itemKey is not null &&
            dispatchType.FindInput("Inputs") is { } inputsInput)
        {
            context.TryGetProperty("Input", out var inputProperty, out _);
            Set("Inputs", inputProperty, InputsExpression(bulkId, declared, itemKey, fixedInputs, inputsInput.Type));
        }
        else if (computedTarget is not null && fixedInputs is not null && itemKey is not null &&
                 dispatchType.FindInput("Inputs") is { } unfilteredInput)
        {
            context.TryGetProperty("Input", out var inputProperty, out _);
            Set("Inputs", inputProperty, InputsExpression(bulkId, null, itemKey, fixedInputs, unfilteredInput.Type));
        }

        var child = new Elsa3Activity
        {
            Id = childId,
            NodeId = childId,
            Name = childId,
            Type = "Elsa.DispatchWorkflow",
            AdditionalProperties = properties
        };
        var childPlan = new Elsa3NodePlan(child, context.Node.JsonPath, bulk) { Resolved = dispatchType };
        foreach (var (key, source) in sourceNames)
            childPlan.SourceNames[key] = source;
        context.Plan.Nodes[child] = childPlan;
        bulk.Activities ??= [];
        bulk.Activities.Insert(0, child);
        context.Node.Slots.Insert(0, new Elsa3SlotChild(DispatchSlot, null, child));

        var branches = new List<Elsa3Activity>();
        AddBranch(context, "ChildCompleted", ChildCompletedSlot, wait, branches);
        AddBranch(context, "ChildFaulted", ChildFaultedSlot, wait, branches);

        context.Plan.BulkDispatches[bulk] = new Elsa3BulkDispatchPlan(bulk, bulkId, child, itemKey ?? DefaultItemKey, wait ?? Elsa3BulkDispatchWait.Expression, branches);
        if (computedTarget is not null)
        {
            var targetName = context.Plan.SourceName(bulk, "WorkflowDefinitionId");
            context.Warning(DispatchTargetComputed, $"Input '{targetName}' {Elsa3ActivityNormalizer.ComputedTargetMessage}.", Elsa3ActivityNormalizer.ComputedTargetGuidance, targetName);
            context.Warning(BulkDispatchTargetComputed,
                $"Input '{targetName}' chooses the workflow to start with an expression, so the conversion cannot read the inputs that workflow declares. The workflow publishes. Every item that carries a member the chosen workflow does not declare, or a member spelled in another letter case than the declared input, will fault its dispatch until the Items expression is changed as the guidance shows. Each child is passed the 'input' entries and every member of its item, under the member's own name. " +
                "Four things differ from Elsa 3. (1) A member the chosen workflow does not declare faults that item's dispatch; Elsa 3 ignored it. " +
                "(2) A member spelled in another letter case than the declared input faults that item's dispatch; Elsa 3 matched it. " +
                $"(3) An item that is not an object is always passed under the item key ('{itemKey ?? DefaultItemKey}'); when the chosen workflow does not declare that key, that item's dispatch faults, where Elsa 3 ignored the item. " +
                "(4) The expression is evaluated for each item, where Elsa 3 evaluated it once, so the items of one activity can start different workflows, or different versions, when its value or the publication changes during the run.",
                "To make the conversion exact, in Elsa 3 and before converting: make the Items expression give objects that carry exactly the inputs the workflows declare, spelled as declared. " +
                "Before: Items is 'return getAcmeOrders();', each order is '{ \"orderId\": 7, \"note\": \"x\" }', and the workflows declare 'OrderId'. " +
                "After: Items is 'return getAcmeOrders().map(order => ({ OrderId: order.orderId }));'. " +
                "Check that every workflow the expression can name declares the same inputs. A fault of one item is the fault of its Dispatch step: it is reported per item and the incident strategy decides what follows.",
                targetName);
        }

        context.Warning(BulkDispatchItemInputs,
            (computedTarget is not null
                ? "Each child is passed every member of its item (see ELS3-BEHAVIOUR-BULK-DISPATCH-TARGET-COMPUTED), and a child-declared 'ParentInstanceId' is no longer filled. "
                : "Elsa 4 passes each child only the inputs its workflow declares: map items by declared name (in any letter case), any other item under the item key, and a child-declared 'ParentInstanceId' is no longer filled. ") +
            "'ChildFaulted' now also runs for cancelled children and children that could not be dispatched. Without a correlation function a child now inherits the parent's correlation id, where Elsa 3 gave it none. " +
            "An expression 'WaitForCompletion' is now evaluated once per item on the Dispatch node, where Elsa 3 evaluated it once.",
            "Check that each child workflow declares the inputs it reads, that a 'ChildFaulted' branch handles cancelled children, and that the child's correlation id is what you expect.");

        void Set(string key, string sourceName, JsonElement value)
        {
            properties[key] = value;
            sourceNames[key] = sourceName;
        }
    }

    // FR-014: Elsa 3 read a non-null literal as raw JSON text, which is not a collection, so it dispatched no child.
    private static void CheckItems(Elsa3RewriteContext context)
    {
        if (!context.Activity.AdditionalProperties.TryGetValue("Items", out var items) ||
            Elsa3TypedValues.IsNullLiteral(items) || !Elsa3TypedValues.TryGetLiteral(items, out _))
            return;

        context.Error(ValueOutsideContract,
            "Input 'items' holds a fixed value typed into the activity (a literal). Elsa 3 read such a value as raw JSON text, which is one piece of text and not a collection, so it dispatched no child workflow.",
            "In Elsa 3, give 'items' an expression that returns the collection, such as JavaScript or a variable, and run the migration again. " +
            "Before: Items is the fixed value '[1, 2, 3]'. After: Items is the JavaScript expression 'return [1, 2, 3];', or 'return getAcmeOrders();' to read the list from a variable. " +
            "Check: the activity now starts one child workflow per item, which it did not do before.",
            context.Plan.SourceName(context.Activity, "Items"));
    }

    // FR-012: removed members mirror the Elsa 3 DispatchWorkflow entry (Removed), whose check the normalizer owns.
    private static void CheckRemoved(Elsa3RewriteContext context, string member, string? elsa3Default)
    {
        if (!context.TryGetProperty(member, out var property, out var value))
            return;
        var rule = new Elsa3MemberRule(member, Elsa3MemberKind.Input, Elsa3MemberRuleKind.RemovedInput, null,
            JsonSerializer.SerializeToElement(elsa3Default, JsonBaseline.Options));
        Elsa3ActivityNormalizer.CheckRemoved(context, rule, property, Normalize(value));
    }

    /// <summary>
    /// The literal id of the workflow to start, which Elsa 4 pins when the parent is published (spec 1242 FR-012); or
    /// null with <paramref name="computed"/> set to the expression that chooses it when the step runs (spec 1255 FR-021).
    /// Both null when the member names no workflow, which is refused.
    /// </summary>
    private static string? TargetId(Elsa3RewriteContext context, out JsonElement? computed)
    {
        computed = null;
        var present = context.TryGetProperty("WorkflowDefinitionId", out var property, out var value);
        value = present ? Normalize(value) : JsonNull;
        if (Elsa3TypedValues.TryGetLiteral(value, out var literal) && !string.IsNullOrWhiteSpace(literal))
            return literal.Trim();

        JsonElement script = default;
        var isExpression = Elsa3TypedValues.IsExpression(value) && Elsa3TypedValues.TryGetExpression(value, out _, out script);
        if (isExpression && !(script.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(script.GetString())))
        {
            computed = value;
            return null;
        }

        if (Elsa3TypedValues.IsBound(value) && !Elsa3TypedValues.TryGetLiteral(value, out _))
            context.Error(ValueOutsideContract,
                isExpression
                    ? $"Input '{property}' has an empty expression, which names no workflow."
                    : $"Input '{property}' is neither a literal id nor an expression that gives one.",
                "In Elsa 3, set it to the definition id of the workflow to start, as fixed text (for example 'acme-credit-check') or as an expression that returns that id, and run the migration again.",
                property);
        else
            context.Error(RequiredInputUnbound,
                $"Input '{property}' names no workflow to start, and the activity cannot work without one.",
                "In Elsa 3, set it to the definition id of the workflow to start, as fixed text (for example 'acme-credit-check') or as an expression that returns that id, and run the migration again.",
                property);
        return null;
    }

    /// <summary>
    /// FR-013: the wait goes to the Dispatch node. Missing is Elsa 3's default, true; null or a valueless literal reads as
    /// false; a literal is parsed in any letter case; an expression is carried. Null when the value is refused.
    /// </summary>
    private static Elsa3BulkDispatchWait? Wait(Elsa3RewriteContext context, out JsonElement? value)
    {
        if (!context.TryGetProperty("WaitForCompletion", out var property, out var raw))
        {
            value = Elsa3TypedValues.CreateLiteral("Boolean", "true");
            return Elsa3BulkDispatchWait.Missing;
        }

        raw = Normalize(raw);
        if (raw.ValueKind == JsonValueKind.Null || !Elsa3TypedValues.IsBound(raw) && !Elsa3TypedValues.IsCaptured(raw))
        {
            value = Elsa3TypedValues.CreateLiteral("Boolean", "false");
            return Elsa3BulkDispatchWait.LiteralFalse;
        }

        if (Elsa3TypedValues.TryGetLiteral(raw, out var literal))
        {
            if (bool.TryParse(literal?.Trim(), out var parsed))
            {
                value = Elsa3TypedValues.CreateLiteral("Boolean", parsed ? "true" : "false");
                return parsed ? Elsa3BulkDispatchWait.LiteralTrue : Elsa3BulkDispatchWait.LiteralFalse;
            }

            value = null;
            context.Error(ValueOutsideContract,
                $"Input '{property}' is the literal '{literal}', which is not true or false.",
                $"Set '{property}' to true or false before converting.",
                property);
            return null;
        }

        value = raw;
        return Elsa3BulkDispatchWait.Expression;
    }

    /// <summary>FR-016: <c>DefaultItemInputKey</c> is a literal, or null or absent for <c>Item</c>. Null when refused.</summary>
    private static string? ItemKey(Elsa3RewriteContext context)
    {
        if (!context.TryGetProperty("DefaultItemInputKey", out var property, out var raw))
            return DefaultItemKey;

        raw = Normalize(raw);
        var isLiteral = Elsa3TypedValues.TryGetLiteral(raw, out var literal);
        if (raw.ValueKind == JsonValueKind.Null || isLiteral && literal is null || !isLiteral && !Elsa3TypedValues.IsBound(raw))
            return DefaultItemKey;
        if (isLiteral && !string.IsNullOrWhiteSpace(literal))
            return literal;

        context.Error(ValueOutsideContract,
            isLiteral
                ? $"Input '{property}' is blank. It names the input of the child workflow that receives each item, and a blank names none."
                : $"Input '{property}' is set by an expression. It names the input of the child workflow that receives each item, and the conversion needs that name as fixed text (a literal key) to write out which input each item goes to.",
            $"In Elsa 3, type the input name as fixed text in '{property}', for example 'AcmeOrder', or remove it to use 'Item' (in the activity's JSON: delete its '{property}' property), and run the migration again. To pass values under other names, put them in the items as members, or use a literal 'input' map.",
            property);
        return null;
    }

    /// <summary>FR-016, Q2: the target's declared inputs, from this import or from Elsa 4. Null (refused) when it is in neither.</summary>
    private static IReadOnlyList<string>? Declared(Elsa3RewriteContext context, string targetId)
    {
        if (context.Plan.Request.BulkDispatchTargetInputs.TryGetValue(targetId, out var declared))
        {
            // Members are matched to declared names in any letter case, so two declared names that differ only in case
            // would both take the same item member, and the item key could name either.
            var clashes = declared.GroupBy(name => name, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1)
                .Select(group => group.ToArray()).ToArray();
            if (clashes.Length == 0)
                return declared;

            context.Error(LiteralKeyAmbiguous,
                $"Workflow '{targetId}' declares inputs that differ only in letter case ({string.Join("; ", clashes.Select(Elsa3ActivityNormalizer.Describe))}). Elsa 3 matched item members to inputs in any letter case, so the conversion cannot tell which input each member fills.",
                $"Rename the inputs of '{targetId}' so that no two differ only in letter case, then convert again.",
                Elsa3ConversionDiagnostics.JsonName("WorkflowDefinitionId"));
            return null;
        }

        context.Error(BulkDispatchTargetUnknown,
            $"Bulk Dispatch Workflows starts the workflow with definition id '{targetId}'. Elsa 3 matched each item's members to that workflow's inputs when it ran; " +
            "the conversion writes that matching out, so it needs the inputs the workflow declares. It found none: " +
            $"the export holds no regular workflow with definition id '{targetId}', and Elsa 4 has no published workflow with that id.",
            $"Make the workflow with definition id '{targetId}' part of the same run, then run the migration again. Find which of these holds, in this order. " +
            $"(1) The export holds no definition with id '{targetId}': export it from Elsa 3 and add the file. " +
            $"(2) The export holds it, but as usable as an activity: this definition then also has an ELS3-REUSABLE-DISPATCH-TARGET-IS-ACTIVITY finding that names it; follow that finding. " +
            $"(3) The export holds it, and the id in 'workflowDefinitionId' differs from it (a typing difference, or the id of a definition that was deleted): select the workflow again in this activity in Elsa 3 and export this workflow again. " +
            "The target need not convert without findings: its declared inputs are enough. A target that is in the export and has findings of its own does not cause this finding; this workflow is then reported as blocked by that target until the target publishes. " +
            "Before: Bulk Dispatch Workflows 'AcmeStartOrders' with workflowDefinitionId 'acme-process-order', and no file of the export has \"definitionId\": \"acme-process-order\". " +
            "After: the export also holds the file of 'acme-process-order'.",
            Elsa3ConversionDiagnostics.JsonName("WorkflowDefinitionId"));
        return null;
    }

    /// <summary>
    /// FR-016: a literal or Object <c>Input</c> map, checked by the #5808 rules and spelled as the target declares each
    /// name. Empty when unset; null when refused. An expression map is refused: scripts are lowered after this rewrite.
    /// </summary>
    private static List<(string Name, JsonElement Value)>? StaticInputs(Elsa3RewriteContext context, string? targetId, IReadOnlyList<string>? declared)
    {
        if (!context.TryGetProperty("Input", out var property, out var raw))
            return [];
        raw = Normalize(raw);
        if (raw.ValueKind == JsonValueKind.Null || !Elsa3TypedValues.IsBound(raw) && !Elsa3TypedValues.IsCaptured(raw))
            return [];

        string? json;
        var isStatic = Elsa3TypedValues.TryGetLiteral(raw, out json) || Elsa3ActivityNormalizer.TryGetObjectExpression(raw, out json);
        if (!isStatic || !Elsa3ActivityNormalizer.TryReadObject(json, out var entries))
        {
            context.Error(ValueOutsideContract,
                isStatic
                    ? $"Input '{property}' is not a JSON object of input names and values."
                    : $"Input '{property}' is set by an expression. The conversion writes out, for each item, which values the child workflow gets. It can do that only with Input values it can read from the workflow file, which is a fixed JSON object and not a script.",
                isStatic
                    ? "Give Input a JSON object of input names and values in the Elsa 3 workflow, or clear it."
                    : "Elsa 3 gave every child the values of Input with the item laid over them: when an item was an object, each of its members became an input of the child, and won over an Input entry of the same name; any other item was passed as one input, named 'Item' unless DefaultItemInputKey names another. " +
                      "So the values this expression adds can travel in the items. In Elsa 3, make the Items expression give objects that already carry those values, clear Input (in the activity's JSON: delete its 'input' property), and run the migration again. " +
                      "Before: Items is 'return getAcmeOrders();' and Input is 'return { region: getAcmeRegion() };'. " +
                      "After: Items is 'return getAcmeOrders().map(order => Object.assign({ region: getAcmeRegion() }, order));' and Input is empty. " +
                      "When the values are fixed, a literal JSON object in Input converts as well ('{ \"region\": \"acme-north\" }'). " +
                      "Check three things: an item that lacks a member an earlier item had no longer gets that earlier item's value (Elsa 3 laid every item over the same Input values, so a member stayed for the items after it, and a child that started late could see a later item's value); every item is an object (wrap a text or a number, for example '({ Item: order, region: getAcmeRegion() })', because only an object's members become inputs); " +
                      "and the child workflow declares an input for every member it reads.",
                property);
            return null;
        }

        if (declared is null)
            return entries;

        var result = new List<(string Name, JsonElement Value)>(entries.Count);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var failed = false;
        foreach (var (key, value) in entries)
        {
            var matches = declared.Contains(key, StringComparer.Ordinal)
                ? [key]
                : declared.Where(name => name.Equals(key, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.Ordinal).ToArray();
            if (matches.Length == 0)
            {
                context.Error(DispatchInputUndeclared,
                    $"Input '{property}' passes '{key}', which workflow '{targetId}' does not declare. Elsa 3 ignored it; Elsa 4 refuses the dispatch.",
                    $"Remove '{key}' from the map, or declare it as an input of '{targetId}'. It declares {Elsa3ActivityNormalizer.Describe(declared)}.",
                    property, key);
                failed = true;
                continue;
            }

            if (matches.Length > 1 || !used.Add(matches[0]))
            {
                context.Error(LiteralKeyAmbiguous,
                    matches.Length > 1
                        ? $"Input '{property}' passes '{key}', which matches more than one input of workflow '{targetId}' in another letter case ({Elsa3ActivityNormalizer.Describe(matches)})."
                        : $"Input '{property}' passes input '{matches[0]}' of workflow '{targetId}' more than once.",
                    "Write each input once, spelled exactly as the target workflow declares it.",
                    property, key);
                failed = true;
                continue;
            }

            if (!StringComparer.Ordinal.Equals(matches[0], key))
                context.Info(LiteralKeyRewritten,
                    $"Input '{property}' key '{key}' was spelled as workflow '{targetId}' declares it, '{matches[0]}'; Elsa 3 matched input names in any letter case.",
                    "Spell input names as the target workflow declares them in new workflows.",
                    property, key);
            result.Add((matches[0], value));
        }

        return failed ? null : result;
    }

    /// <summary>
    /// FR-018: a branch runs only for an awaited child. With a literal-false wait Elsa 3 never ran it, so it is dropped.
    /// </summary>
    private static void AddBranch(Elsa3RewriteContext context, string member, string slot, Elsa3BulkDispatchWait? wait, List<Elsa3Activity> branches)
    {
        if (!context.TryGetProperty(member, out var property, out var value) || value.ValueKind != JsonValueKind.Object)
            return;

        if (wait == Elsa3BulkDispatchWait.LiteralFalse)
        {
            context.Warning(DeadConnectionRemoved,
                $"Branch '{property}' runs only for awaited children, and this bulk dispatch never waits, so Elsa 3 never ran it; it is removed.",
                "Remove the branch from the Elsa 3 workflow, or set 'waitForCompletion' to true.",
                property);
            return;
        }

        if (context.AddChild(slot, null, value, $"{context.Node.JsonPath}{Elsa3ConversionDiagnostics.FormatProperty(property)}") is { } branch)
            branches.Add(branch);
    }

    /// <summary>
    /// FR-016: the Dispatch node's per-item <c>Inputs</c>, an Elsa 4 expression bound to the bulk node's
    /// <c>currentItem</c>. In order: the static entries; then a map item's members that the target declares, matched in any
    /// letter case and passed in the declared spelling, or any other item under the item key when the target declares it.
    /// The item wins a clash. The item is read as the pinned variable <c>variables.currentItem</c>, as the lowerer writes a
    /// variable read. Declared names appear as literals, and item members are read only through
    /// <c>Object.entries</c>, never by computed member access, which the read analysis treats as possible state access.
    /// <para>
    /// With <paramref name="declared"/> null the target is chosen by an expression (spec 1255 FR-021), so no declared
    /// names are known: every member of a map item is passed under its own name, and any other item under the item key.
    /// </para>
    /// </summary>
    private static JsonElement InputsExpression(
        string bulkId,
        IReadOnlyList<string>? declared,
        string itemKey,
        IReadOnlyList<(string Name, JsonElement Value)> fixedInputs,
        Elsa.Primitives.Models.TypeReference inputsType)
    {
        var keyMatches = declared?.Where(name => name.Equals(itemKey, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.Ordinal).ToArray() ?? [];
        var key = keyMatches.Length >= 1 ? keyMatches[0] : null;
        var source = declared is null
            ? new StringBuilder()
                .Append("(function (item) { var picked = []; ")
                .Append("if (item !== null && typeof item === 'object' && !Array.isArray(item)) { picked = Object.entries(item); } ")
                .Append($"else {{ picked = [[{Json(itemKey)}, item]]; }} ")
                .Append("return Object.assign({}, ").Append(FixedObject(fixedInputs)).Append(", Object.fromEntries(picked)); })")
                .Append($"(variables.{CurrentItem})")
                .ToString()
            : new StringBuilder()
            .Append("(function (item) { var picked = []; ")
            .Append("if (item !== null && typeof item === 'object' && !Array.isArray(item)) { var members = Object.entries(item); ")
            .Append("picked = ").Append(Json(declared)).Append(".map(function (name) { var lower = name.toLowerCase(); ")
            .Append("return [name, members.filter(function (member) { return member[0].toLowerCase() === lower; })]; })")
            .Append(".filter(function (match) { return match[1].length > 0; })")
            .Append(".map(function (match) { if (match[1].length > 1) { throw new Error(\"The item has members '\" + ")
            .Append("match[1].map(function (member) { return member[0]; }).join(\"', '\") + ")
            .Append("\"', which differ only in letter case and all match input '\" + match[0] + \"'. Keep one of them.\"); } ")
            .Append("return [match[0], match[1][0][1]]; }); } ")
            .Append(key is null ? string.Empty : $"else {{ picked = [[{Json(key)}, item]]; }} ")
            .Append("return Object.assign({}, ").Append(FixedObject(fixedInputs)).Append(", Object.fromEntries(picked)); })")
            .Append($"(variables.{CurrentItem})")
            .ToString();
        var expression = new ExpressionDefinition(
            "JavaScript",
            source,
            inputsType,
            new Dictionary<string, ExpressionParameterBinding>(StringComparer.Ordinal)
            {
                [ExpressionParameterSurfaces.VariablesKey(CurrentItem)] = new VariableExpressionParameterBinding(bulkId, CurrentItem, ExpressionParameterSurfaces.Variables)
            },
            JsonSerializer.SerializeToElement(new { }, JsonBaseline.Options),
            ExpressionCapabilityProfiles.BindingReadonlyV1);
        return JsonSerializer.SerializeToElement(new
        {
            typeName = "Object",
            expression = new { type = "JavaScript", value = expression }
        }, JsonBaseline.Options);
    }

    private static string FixedObject(IReadOnlyList<(string Name, JsonElement Value)> entries)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JsonBaseline.Options.Encoder }))
        {
            writer.WriteStartObject();
            foreach (var (name, value) in entries)
            {
                writer.WritePropertyName(name);
                value.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string Json<T>(T value) => JsonSerializer.Serialize(value, JsonBaseline.Options);

    // Spec 267 (research R-5): a literal holding null converts as a JSON null does.
    private static JsonElement Normalize(JsonElement value) => Elsa3TypedValues.IsNullLiteral(value) ? JsonNull : value;
}
