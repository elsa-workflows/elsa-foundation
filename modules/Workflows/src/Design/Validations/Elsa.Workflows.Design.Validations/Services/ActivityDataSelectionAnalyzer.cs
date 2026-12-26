using Elsa.Serialization.Core;
using Elsa.Expressions.Core.Contracts;
using System.Collections.Immutable;
using System.Text.Json;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Events.Core.Contracts;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Workflows.Design.Validations.Core.Events;
using Elsa.Workflows.Design.Validations.Internal;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Design.Validations.Services;

/// <summary>The scoped authority for canonical source identities, causal availability and metadata acquisition.</summary>
internal sealed class ActivityDataSelectionAnalyzer(
    IActivityStructureService structures,
    CatalogVersionResolver catalog,
    ScopedVariablePicker variables,
    ScopedVariableResolver variableResolver,
    IEnumerable<IActivitySerializedShapeSource> shapeSources,
    IInlineEventPublisher events,
    IOptions<WorkflowDesignValidatorOptions> options,
    IActivityBindingConversionPreviewer? conversionPreviewer = null) : IActivityDataSelectionAnalyzer
{
    public async ValueTask<ActivityDataSelectionAnalysis> AnalyzeAsync(
        ActivityDataSelectionDocument document,
        ActivityDataSelectionTarget? target = null,
        ActivityDataSelectionQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        var findings = new List<ValidationError>();
        var graph = new ActivityDataSelectionGraph(structures);
        graph.Build(document.RootActivity, options.Value.MaxRecursionDepth, findings, cancellationToken, document.CompiledBoundaryInputs);
        if (findings.Count > 0) return Result(document, null, [], findings);
        var context = new Request(document, graph, options.Value.MaxRecursionDepth);

        if (target is null)
        {
            context.WholeVisibility = variableResolver.Resolve(document.Variables, document.RootActivity, context.MaxDepth, includeIterationScopes: true);
            if (query is not null)
                findings.Add(new("$workflow", "ActivityData/InvalidQuery", "A source query requires a consuming input."));
            var memberReads = ImmutableArray.CreateBuilder<ActivityDataMemberReadFacts>();
            foreach (var node in graph.Nodes)
            foreach (var input in node.Inputs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var facts = await Target(context, new(node.Node.NodeId, input.ReferenceKey), cancellationToken);
                if (facts?.IsCredential == true && !CredentialInputBinding.IsAccepted(true, input))
                    findings.Add(new(Path(node, input.ReferenceKey), CredentialInputBinding.RuleId, "A credential input accepts only a secret reference."));
                if (context.ConnectionTargets.Contains(new(node.Node.NodeId, input.ReferenceKey)) &&
                    !ConnectionInputBinding.IsAccepted(input))
                    findings.Add(new(Path(node, input.ReferenceKey), ConnectionInputBinding.RuleId, "A connection input accepts only a connection reference."));
                if (facts?.Constraint is { } constraint && input.IsBound() &&
                    !constraint.AllowedExpressionTypes.Contains(ConstraintRole(input.Value.ExpressionType), StringComparer.OrdinalIgnoreCase))
                    findings.Add(new(Path(node, input.ReferenceKey), constraint.ReasonCode, constraint.Message));
                foreach (var binding in ActivityDataReadBinding.Read(input.Value))
                {
                    var path = Path(node, input.ReferenceKey);
                    var source = await Resolve(context, node, binding, path, findings, cancellationToken);
                    if (source?.MemberRead is { } memberRead) memberReads.Add(memberRead);
                    if (document.ValidateBindingConversions && await PreviewConversion(context, input, facts, source, binding, cancellationToken) is { Rejection: { } rejection } preview)
                        findings.Add(new(path, $"ValueConversion/{preview.ReasonCode}", rejection));
                    // Publication can honour an explicit conversion only from a member whose contract it knows, and only a
                    // typed result member is known; say so here, before publishing, rather than only when it refuses.
                    if (source is { Binding: not null } && binding.IsMemberRead && input.Conversion is { Mode: not AuthoredValueConversionMode.Auto } &&
                        source.MemberRead is not { IsKnown: true })
                        findings.Add(new(path, "ActivityData/SelectedMemberContractUnknown",
                            "This member read's member is not typed at publication, so only the default conversion can be honoured."));
                }
            }
            return Result(document, null, [], findings) with { MemberReads = memberReads.ToImmutable() };
        }

        var consumer = string.IsNullOrWhiteSpace(target.NodeId) ? null : graph.Find(target.NodeId);
        var targetFacts = consumer is null ? null : await Target(context, target, cancellationToken);
        if (consumer is null || targetFacts is null)
        {
            findings.Add(new($"{target.NodeId}/inputs/{target.InputKey}", "ActivityData/UnknownTarget", "The consuming input is not declared by this canonical candidate and its catalog."));
            return Result(document, null, [], findings);
        }
        query ??= new();
        var expressionQuery = query.ExpressionType is not null;
        if (!Valid(query) || query.ParameterSource is not null && !expressionQuery ||
            query.Source is not null && (expressionQuery || query.ParameterSource is not null))
        {
            findings.Add(new(Path(consumer, target.InputKey), "ActivityData/InvalidQuery", "Source query bounds or literal member path are invalid."));
            return Result(document, targetFacts, [], findings);
        }
        if (!query.IncludeSources)
        {
            if (query.Source is not null || query.ParameterSource is not null || !query.MemberPath.IsEmpty)
                findings.Add(new(Path(consumer, target.InputKey), "ActivityData/InvalidQuery", "Target-only analysis does not select a source."));
            ActivityBindingConversionPreview? conversion = null;
            var input = consumer.Inputs.FirstOrDefault(state => state.ReferenceKey == target.InputKey);
            if (query.PreviewBindingConversion && findings.Count == 0 && conversionPreviewer is not null &&
                input?.Value?.ExpressionType?.Equals("ActivityResult", StringComparison.OrdinalIgnoreCase) == true)
            {
                var binding = ActivityDataReadBinding.Direct(input.Value.ExpressionType, input.Value.Value);
                var source = await Resolve(context, consumer, binding, Path(consumer, target.InputKey), findings, cancellationToken);
                if (findings.Count == 0)
                    conversion = await PreviewConversion(context, input, targetFacts, source, binding, cancellationToken);
            }
            return Result(document, targetFacts, [], findings) with { BindingConversion = conversion };
        }
        if (expressionQuery && (!ActivityDataReadBinding.IsPortableSyntax(query.ExpressionType!) || targetFacts.IsCredential == true ||
            targetFacts.Constraint is { } expressionConstraint && !expressionConstraint.AllowedExpressionTypes.Contains(query.ExpressionType!, StringComparer.OrdinalIgnoreCase)))
        {
            findings.Add(new(Path(consumer, target.InputKey), "ActivityData/SourceRestricted", "This input does not admit expression source insertion."));
            return Result(document, targetFacts, [], findings);
        }
        if (query.Source is null && query.ParameterSource is null && !query.MemberPath.IsDefaultOrEmpty)
        {
            findings.Add(new(Path(consumer, target.InputKey), "ActivityData/InvalidQuery", "A literal member path requires a focused source."));
            return Result(document, targetFacts, [], findings);
        }

        var candidates = new List<Source>();
        if (query.ParameterSource is not null)
        {
            var binding = ActivityDataReadBinding.Parameter(query.ParameterSource);
            // Owner decision (17 Nov, #4522): with member reads off, expression insertion offers no member navigation.
            // A member path is refused as a native member read is; the whole value of the same source stays offered,
            // and its shape still describes the members. As on the native path, a kind with no whole read is
            // InvalidSource in either setting; otherwise the member-reads check comes first and is the one finding.
            if (binding is null)
                findings.Add(new(Path(consumer, target.InputKey), "ActivityData/InvalidSource", "This parameter kind is not a selectable whole data source."));
            else if (!query.MemberPath.IsDefaultOrEmpty && !options.Value.MemberReads)
                findings.Add(new(Path(consumer, target.InputKey), "ActivityData/UnsupportedMemberBinding",
                    "Member reads are off on this server, so expression insertion cannot select a member of this source. Insert the whole value and write the member access in the expression."));
            else if (await Resolve(context, consumer, binding, Path(consumer, target.InputKey), findings, cancellationToken) is { } source)
                candidates.Add(source);
        }
        else if (query.Source is not null)
        {
            var binding = ActivityDataReadBinding.Direct(query.Source.ExpressionType, query.Source.Value);
            // A member of a result or variable the whole read names is offered as the member read itself, decided by
            // the same admission that publication applies to a stored one.
            var memberRole = binding switch
            {
                { Role: "ActivityResult", IsDirect: true, Scope: null, Error: null } => ActivityDataReadRoles.ActivityResultMember,
                { Role: "Variable", Error: null } => ActivityDataReadRoles.VariableMember,
                { Role: "WorkflowRequest", Path: null, Error: null } => ActivityDataReadRoles.WorkflowRequestMember,
                { Role: "Input", Error: null } => ActivityDataReadRoles.InputMember,
                _ => null
            };
            // A member path always asks for a member read, so it is never answered with the whole read: with member
            // reads off the member read is refused as a stored one is, and a source with no member read is invalid.
            if (!query.MemberPath.IsDefaultOrEmpty)
                binding = memberRole is null
                    ? binding.Error is null ? binding with { Error = "InvalidSource" } : binding
                    : ActivityDataMemberPath.IsWithinBounds(query.MemberPath)
                        ? binding with { Role = memberRole, MemberPath = query.MemberPath }
                        : binding with { Role = memberRole, Error = "InvalidMemberPath" };
            var source = await Resolve(context, consumer, binding, Path(consumer, target.InputKey), findings, cancellationToken);
            if (source is not null)
            {
                // Return only canonical identity fields. Ignored authored/client fields are never metadata.
                candidates.Add(source);
            }
        }
        else
        {
            foreach (var input in document.Inputs)
            {
                var source = await Resolve(context, consumer, new("Input", input.ReferenceKey), Path(consumer, target.InputKey), findings, cancellationToken);
                if (source is not null) candidates.Add(source);
            }
            foreach (var visible in Visible(context, consumer))
            {
                var scope = AuthoredScope(document, visible.ScopeId);
                var source = await Resolve(context, consumer, new("Variable", visible.Variable.ReferenceKey, scope), Path(consumer, target.InputKey), findings, cancellationToken);
                if (source is not null) candidates.Add(source);
            }
            foreach (var producer in graph.Nodes.OrderBy(node => graph.Rank(node, consumer)))
            {
                if (ReferenceEquals(producer, consumer) || ActivityDataSelectionGraph.CrossesOutOfScope(producer, consumer) ||
                    graph.IsBackEdge(producer, consumer) || RequiresReturn(producer) && !graph.HasExplicitReturn(producer)) continue;
                var availability = graph.Assess(producer, consumer).Availability;
                if (availability == ActivityChildResultAvailability.Unavailable) continue;
                var version = await catalog.Find(producer.Node.ActivityVersionId, cancellationToken);
                if (version is null) continue;
                foreach (var projection in new[] { "$result" }.Concat(version.Outputs.Select(output => output.ReferenceKey)).Distinct(StringComparer.Ordinal))
                {
                    // No scope is invented: static order facts do not establish one. The source carries a binding
                    // without a scope when publication would admit it, and stays inspectable with a reason when it
                    // would not; portable identity is separate.
                    var source = await Resolve(context, consumer,
                        new("ActivityResult", producer.Node.NodeId, Projection: projection) { IsDirect = true },
                        Path(consumer, target.InputKey), findings, cancellationToken, admitOccurrence: false);
                    if (source is not null) candidates.Add(source);
                }
            }
        }

        var allowed = candidates.Where(source => expressionQuery || targetFacts.Constraint is not { } constraint ||
            // A refused variable or input read has neither: it stays, so that the query says why.
            (ConstraintRole(source.Binding?.ExpressionType) ?? (source.ActivityResultSource is null ? null : "ActivityResult")) is not { } role ||
            constraint.AllowedExpressionTypes.Contains(role, StringComparer.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(query.Search))
            allowed = allowed.Where(source => source.DisplayName.Contains(query.Search, StringComparison.OrdinalIgnoreCase)
                || source.Id.Contains(query.Search, StringComparison.OrdinalIgnoreCase));
        var page = allowed.Skip(query.Skip).Take(query.Take + 1).ToArray();
        var budget = new ShapeBudget(query.ShapeLimits.MaximumMembers, query.ShapeLimits.MaximumDepth);
        // Opted-in Declared members are advisory: they get a budget of their own and never crowd out proven shapes.
        var declaredBudget = new ShapeBudget(query.ShapeLimits.MaximumMembers, query.ShapeLimits.MaximumDepth);
        var factsBuilder = ImmutableArray.CreateBuilder<ActivityDataSelectionSourceFacts>();
        foreach (var source in page.Take(query.Take))
        {
            var limits = new ActivitySerializedShapeLimits(query.ShapeLimits.MaximumDepth,
                source.Version is null && query.IncludeDeclaredMembers ? Math.Max(budget.Remaining, declaredBudget.Remaining) : budget.Remaining);
            var shape = await Shape(source, document, query.MemberPath, limits, cancellationToken, query.IncludeDeclaredMembers);
            shape = shape.State == ActivitySerializedShapeState.Declared ? declaredBudget.Bound(shape) : budget.Bound(shape);
            ExpressionParameterBinding? parameter = null;
            if (expressionQuery && source.ParameterSource is { } proposed)
            {
                // Browsing direct candidates cannot authorize portable reads: use publication's existing
                // parameter path, including causal/scope/known-absence rules, before offering one.
                var parameterFindings = new List<ValidationError>();
                var parameterRead = ActivityDataReadBinding.Parameter(proposed);
                if (parameterRead is not null && await Resolve(context, consumer, parameterRead, Path(consumer, target.InputKey), parameterFindings, cancellationToken) is not null && parameterFindings.Count == 0)
                {
                    var refusal = await ParameterPathRefusal(source, document, query.MemberPath, shape, cancellationToken);
                    if (refusal is null) parameter = proposed;
                    else parameterFindings.Add(new(Path(consumer, target.InputKey), refusal, "This metadata path cannot be used for expression insertion."));
                }
                if (query.ParameterSource is not null) findings.AddRange(parameterFindings);
            }
            if (query.ParameterSource is not null && parameter is null) continue;
            factsBuilder.Add(new(source.Id, source.DisplayName, source.ScopeId, source.Binding, source.Availability, shape, source.ReasonCode)
            { ActivityResultSource = source.ActivityResultSource, ParameterSource = parameter, ParameterPath = parameter is null ? null : query.MemberPath });
        }
        if (query.Source is not null && candidates.Count > 0 && !factsBuilder.Any())
            findings.Add(new(Path(consumer, target.InputKey), "ActivityData/SourceRestricted", "The owning input contract does not accept this source role."));
        return Result(document, targetFacts, factsBuilder.ToImmutable(), findings, page.Length > query.Take) with { ExpressionType = query.ExpressionType };
    }

    private async ValueTask<ActivityDataSelectionTargetFacts?> Target(Request context, ActivityDataSelectionTarget target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (context.Targets.TryGetValue(target, out var cached)) return cached;
        var location = context.Graph.Find(target.NodeId);
        if (location is null) return null;
        var projection = location.Projection.Inputs.Where(input => input.ReferenceKey == target.InputKey).ToArray();
        if (projection.Length > 1) return null;
        var version = location.Node.Intrinsic is null ? await catalog.Find(location.Node.ActivityVersionId, ct) : null;
        var definitions = projection.FirstOrDefault()?.Definition is { } projected ? new[] { projected }
            : version?.Inputs.Where(input => input.ReferenceKey == target.InputKey).ToArray() ?? [];
        if (projection.Length == 0 && location.Projection.ConsumedInputKeys.Contains(target.InputKey, StringComparer.Ordinal)) return null;
        InputDefinition? definition = definitions.Length == 1 ? definitions[0] : null;
        if (location.Node.Intrinsic is { ValueType: { } valueType } intrinsic && target.InputKey == "value")
        {
            var type = intrinsic.Variable is { } variable
                ? Visible(context, location).FirstOrDefault(item => item.Variable.ReferenceKey == variable.ReferenceKey &&
                    item.ScopeId == NormalizeScope(context.Document, variable.DeclaringScopeId))?.Variable.Type ?? valueType
                : valueType;
            if (intrinsic.Kind == AuthoredWorkflowIntrinsicKind.SetOutput &&
                location.Node.Inputs.FirstOrDefault(input => input.ReferenceKey == "name")?.Value is { } nameArgument &&
                StringComparer.OrdinalIgnoreCase.Equals(nameArgument.ExpressionType, "Literal"))
            {
                var name = nameArgument.Value is JsonElement { ValueKind: JsonValueKind.String } json ? json.GetString() : null;
                type = context.Document.Outputs.FirstOrDefault(output => StringComparer.Ordinal.Equals(output.Name, name))?.Type ?? type;
            }
            definition = new("value", "Value", type, StorageDriverType: null, DisplayName: "Value", Category: null,
                IsNullable: true, IsRequired: true);
        }
        if (definition is null) return null;
        var constraints = new List<ActivityDataInputConstraint>();
        if (definition.IsCredential == true)
            constraints.Add(new("Credential", [CredentialInputBinding.SecretExpressionType], CredentialInputBinding.RuleId,
                "A credential input accepts only a secret reference."));
        // Match the existing compiler's canonical connection declaration without adding a Design-to-Runtime dependency.
        if (!string.IsNullOrWhiteSpace(definition.ConnectionType) || definition.Type.Alias == "Elsa.Activities.ConnectionReference")
        {
            context.ConnectionTargets.Add(target);
            constraints.Add(new("Connection", [ConnectionInputBinding.ConnectionExpressionType], ConnectionInputBinding.RuleId,
                "A connection input accepts only a connection reference."));
        }
        if (version is not null)
        {
            var collecting = new InputConstraintsCollecting(version, target.InputKey);
            // IInlineEventPublisher selects Sequential and awaits the canonical event pipeline.
            await events.Publish(collecting, ct);
            constraints.AddRange(collecting.Constraints);
        }
        var merged = Intersect(constraints);
        return context.Targets[target] = new(target, definition.DisplayName, definition.Type, definition.IsNullable,
            definition.IsRequired, projection.Length > 0, merged, definition.IsSensitive, definition.IsCredential);
    }

    private async ValueTask<Source?> Resolve(Request context, ActivityDataSelectionGraph.Location consumer,
        ActivityDataReadBinding binding, string path, ICollection<ValidationError> findings, CancellationToken ct, bool admitOccurrence = true)
    {
        var source = await Admit(context, consumer, binding, path, findings, ct, admitOccurrence);
        // The run knows when an input or an output is sensitive as a whole. It does not know what a shape marks inside a
        // value, so the consuming input would hold a marked member unprotected.
        if (source is not { Binding: not null } || !binding.IsMemberRead ||
            !await IsProtected(source with { IsSensitive = null, IsCredential = null }, context.Document, binding.MemberPath, ct))
            return source;
        findings.Add(new(path, "ActivityData/ProtectedSource", "The selected member, or a value that holds it, is declared sensitive or a credential, so it cannot be read on its own."));
        return source with { Binding = null, MemberRead = null, ReasonCode = "ProtectedSource" };
    }

    private async ValueTask<Source?> Admit(Request context, ActivityDataSelectionGraph.Location consumer,
        ActivityDataReadBinding binding, string path, ICollection<ValidationError> findings, CancellationToken ct, bool admitOccurrence)
    {
        ct.ThrowIfCancellationRequested();
        var memberRead = binding.Role == ActivityDataReadRoles.ActivityResultMember;
        if (binding.IsMemberRead && !options.Value.MemberReads)
        {
            findings.Add(new(path, "ActivityData/UnsupportedMemberBinding", "The source binding is malformed or uses a member-read contract not supported by this server."));
            return null;
        }
        if (binding.Error is not null)
        {
            findings.Add(new(path, $"ActivityData/{binding.Error}", "The source binding is malformed or uses a member-read contract not supported by this server."));
            return null;
        }
        if (binding.Role is "Input" or "WorkflowRequest" or ActivityDataReadRoles.InputMember or ActivityDataReadRoles.WorkflowRequestMember)
        {
            // A member read of a request member or a declared input is admitted exactly as the whole read of it, and
            // never typed: a request can be seeded by any caller, so the runtime checks the member when it reads it.
            var requestRead = binding.Role is "WorkflowRequest" or ActivityDataReadRoles.WorkflowRequestMember;
            var memberOfInput = binding.IsMemberRead;
            var input = requestRead
                ? context.RequestInputs.GetValueOrDefault(binding.Key) is [var requested] ? requested : null
                : context.InputIndex.TryFind(binding.Key, out var declared) ? declared : null;
            if (input is null)
            {
                findings.Add(new(path, "ActivityData/UnknownInput", context.WorkflowBoundary
                    ? "The referenced workflow input is missing or ambiguous. Declare the input before reading its request value."
                    : "The referenced boundary input is missing or ambiguous."));
                return null;
            }
            // A workflow's inputs are its request members, keyed by name, and publication lowers a stored Input or
            // InputMember read to that request read; so a workflow offers the request read itself. A reusable body,
            // whose inputs are its boundary's, keeps offering the Input or InputMember read.
            var value = binding.Role is "Input" or ActivityDataReadRoles.InputMember && !context.WorkflowBoundary
                ? memberOfInput
                    ? new ArgumentValue(JsonSerializer.SerializeToElement(new { referenceKey = input.ReferenceKey, memberPath = binding.MemberPath }, options: Elsa.Serialization.Core.JsonBaseline.Options), ActivityDataReadRoles.InputMember)
                    : ArgumentValue.FromClr(new VariableReference(input.ReferenceKey), "Input")
                : RequestRead(context.WorkflowBoundary ? input.Name : input.ReferenceKey, binding, memberOfInput);
            return new($"input:{input.ReferenceKey}", input.DisplayName, null, value,
                ActivityChildResultAvailability.Definite, input.Type, null, null, context.WorkflowBoundary || input.IsNullable, input.IsSensitive, input.IsCredential,
                binding.Path is null ? null : "LegacyRequestPath")
            { ParameterSource = context.WorkflowBoundary ? new WorkflowRequestExpressionParameterBinding(input.Name, binding.Path) : null };
        }
        if (binding.Role is "Variable" or ActivityDataReadRoles.VariableMember)
        {
            // A member read of a variable is admitted exactly as the whole read of it; its member is never typed here,
            // because a variable can hold JSON from any writer, so the runtime checks the member when it reads it.
            var scope = NormalizeScope(context.Document, binding.Scope);
            var matches = Visible(context, consumer).Where(item => item.ScopeId == scope && item.Variable.ReferenceKey == binding.Key).ToArray();
            if (matches.Length != 1)
            {
                findings.Add(new(path, "Variable/UnresolvableReference", "The referenced variable is missing, ambiguous or outside the consuming scope."));
                return null;
            }
            var variable = matches[0].Variable;
            var authoredScope = AuthoredScope(context.Document, scope);
            ArgumentValue read = binding.Role == ActivityDataReadRoles.VariableMember
                ? new(JsonSerializer.SerializeToElement(new { referenceKey = variable.ReferenceKey, declaringScopeId = authoredScope, memberPath = binding.MemberPath }), ActivityDataReadRoles.VariableMember)
                : ArgumentValue.FromClr(new VariableReference(variable.ReferenceKey, authoredScope), "Variable");
            return new($"variable:{authoredScope}:{variable.ReferenceKey}", variable.Name, scope,
                read, ActivityChildResultAvailability.Definite, variable.Type, null, null, null, null, null)
            { ParameterSource = new VariableExpressionParameterBinding(authoredScope, variable.ReferenceKey) };
        }
        if (binding.Role != "ActivityResult" && !memberRead)
        {
            findings.Add(new(path, "ActivityData/InvalidSource", "The requested source role is not a readable data source."));
            return null;
        }
        var producer = context.Graph.Find(binding.Key);
        if (producer is null || context.Graph.IsAmbiguous(binding.Key))
        {
            findings.Add(new(path, "ValueFlow/UnavailableProducer", $"Result producer '{binding.Key}' is not present unambiguously in the canonical graph."));
            return null;
        }
        if (ActivityDataSelectionGraph.CrossesOutOfScope(producer, consumer) || RequiresReturn(producer) && !context.Graph.HasExplicitReturn(producer))
        {
            findings.Add(new(path, "ValueFlow/ScopeBoundary", "This result crosses a structured scope without an explicit typed return, collection, merge or reduction."));
            return null;
        }
        if (context.Graph.IsBackEdge(producer, consumer))
        {
            findings.Add(new(path, "ValueFlow/CyclicBackEdge", "This result lookup crosses a cyclic back-edge; transfer iteration state explicitly."));
            return null;
        }
        var availability = context.Graph.Assess(producer, consumer).Availability;
        var notDefinite = !binding.IsOptional && availability != ActivityChildResultAvailability.Definite;
        if (admitOccurrence && notDefinite)
            findings.Add(new(path, "ValueFlow/UnavailableProducer", "The required result producer is not causally available on every path to this input."));
        // A direct binding without a scope names only the producer. It is sound only where the owning structure and
        // every structure above it say that no earlier run of the producer can also lead to this input; one that has
        // not said is not trusted. Browsing and publication both decide here, so what is offered is what is admitted.
        // Bindings that declare a scope and expression parameters keep their existing rules (#4056).
        var declaresNoScope = binding.IsDirect && binding.Scope is null;
        var earlierRun = declaresNoScope && context.Graph.EarlierProducerRunCanReachConsumer(producer, consumer);
        if (admitOccurrence && earlierRun && !notDefinite)
            findings.Add(new(path, "ValueFlow/EarlierProducerRun", "The owning structure, or a structure around it, does not establish that only one run of this producer can lead to this input, so a result binding without a scope cannot tell its runs apart. Carry the value in a variable instead."));
        var version = await catalog.Find(producer.Node.ActivityVersionId, ct);
        if (version is null)
        {
            findings.Add(new(path, "ActivityData/UnknownProducerContract", "The referenced producer's catalog contract is unavailable."));
            return null;
        }
        var outputs = version.Outputs.Where(output => output.ReferenceKey == binding.Projection).ToArray();
        if (binding.Projection != "$result" && outputs.Length != 1)
        {
            findings.Add(new(path, "ActivityData/UnknownProjection", "The referenced result projection is not declared unambiguously by the actual producer contract."));
            return null;
        }
        // Publication refuses a whole result the producer declares no type for, so a browsed one gets no binding either.
        var wholeShape = binding.Projection == "$result" ? await ResultShape(context, version, "$result", ct) : null;
        var noTypedResult = wholeShape is { State: ActivitySerializedShapeState.Unavailable, ReasonCode: "activity.shape.no-typed-result" };
        if (admitOccurrence && noTypedResult)
        {
            findings.Add(new(path, "ActivityData/UnknownProjection", "The admitted producer contract declares no typed whole result."));
            return null;
        }
        var output = binding.Projection != "$result" && outputs.Length == 1 ? outputs[0] : null;
        var knownWhole = wholeShape is { State: ActivitySerializedShapeState.Known or ActivitySerializedShapeState.Truncated } ? wholeShape : null;
        var sensitive = producer.Node.Outputs.Any(state => state.IsSensitive == true &&
            (binding.Projection == "$result" || state.ReferenceKey == binding.Projection));
        var admitted = declaresNoScope && !notDefinite && !earlierRun && !noTypedResult;
        // A member read is admitted exactly as the whole read of the same result, and then by its path; a read the
        // whole-read rules refuse is not typed, so it reports that refusal alone.
        var member = memberRead && admitted ? await Member(context, binding, version, path, findings, ct) : null;
        // A declared scope is returned as supplied. Without one, the binding is returned only when the checks above
        // admit it, so what a client stores unchanged is what publication accepts.
        ArgumentValue? direct = memberRead
            ? admitted && member!.Refusal is null
                ? new(JsonSerializer.SerializeToElement(new { producerNodeId = producer.Node.NodeId, projectionKey = binding.Projection,
                    isOptional = binding.IsOptional, memberPath = binding.MemberPath }), ActivityDataReadRoles.ActivityResultMember)
                : null
            : binding.Scope is not null
                ? new(JsonSerializer.SerializeToElement(new { producerNodeId = producer.Node.NodeId, projectionKey = binding.Projection,
                    producerScopeId = binding.Scope, isOptional = binding.IsOptional }), "ActivityResult")
                : admitted
                    ? new(JsonSerializer.SerializeToElement(new { producerNodeId = producer.Node.NodeId, projectionKey = binding.Projection,
                        isOptional = binding.IsOptional }), "ActivityResult")
                    : null;
        return new($"activity:{producer.Node.NodeId}:{binding.Projection}",
            output is null ? producer.Node.NodeId : $"{producer.Node.NodeId} · {output.DisplayName}", producer.Parent?.Node.NodeId,
            direct, availability, output?.Type ?? knownWhole?.Type, version, binding.Projection, output?.IsNullable,
            sensitive ? true : knownWhole?.IsSensitive, knownWhole?.IsCredential,
            availability switch {
                ActivityChildResultAvailability.Conditional => "ConditionalOccurrence",
                ActivityChildResultAvailability.Unknown => "AvailabilityUnknown",
                ActivityChildResultAvailability.Unavailable => "UnavailableProducer",
                _ when earlierRun => "EarlierProducerRun",
                _ when noTypedResult => "NoTypedResult",
                _ when member?.Refusal is { } refusal => refusal,
                _ => null
            }) { ActivityResultSource = new(producer.Node.NodeId, binding.Projection!, binding.IsOptional),
                ParameterSource = new ActivityResultExpressionParameterBinding(producer.Node.NodeId, binding.Projection!, binding.IsOptional),
                Representation = output?.SourceRepresentation ?? knownWhole?.Representation,
                MemberRead = member is { Refusal: null } ? member.Facts : null };
    }

    /// <summary>
    /// Types a member read from the producer's serialized shape. A member the shape proves absent, or one looked up in
    /// a value that has no members, is refused here; a member whose type the shape establishes is known; anything the
    /// shape cannot establish is left for the runtime to check when it reads the member.
    /// </summary>
    private async ValueTask<MemberReadAnalysis> Member(Request context, ActivityDataReadBinding binding, IActivityDefinitionVersion version,
        string path, ICollection<ValidationError> findings, CancellationToken ct)
    {
        var deferred = new ActivityDataMemberReadFacts(path, binding.Key, binding.Projection!, binding.MemberPath, IsKnown: false);
        ActivitySerializedShape? owned = null;
        foreach (var provider in shapeSources)
        {
            var candidate = await provider.DescribeResultAsync(version, binding.Projection!, binding.MemberPath, new(0, 0), ct);
            if (candidate is null) continue;
            if (owned is not null) throw new InvalidOperationException("More than one serialized-shape source owns the admitted data contract.");
            owned = candidate;
        }
        switch (owned?.ReasonCode)
        {
            case "activity.shape.member-not-declared":
                findings.Add(new(path, "ActivityData/UnknownMember", "The producer's result declares no member at this path."));
                return new(deferred, "UnknownMember");
            case "activity.shape.member-parent-not-object":
                findings.Add(new(path, "ActivityData/MemberParentNotObject", "A member on this path is looked up in a value that has no members."));
                return new(deferred, "MemberParentNotObject");
        }
        if (owned is { State: ActivitySerializedShapeState.Known or ActivitySerializedShapeState.Truncated, Type: { } type } &&
            !string.IsNullOrWhiteSpace(owned.ProfileRevision))
            return new(deferred with
            {
                IsKnown = true,
                SelectedType = type,
                MayBeAbsent = owned.Presence switch
                {
                    ActivitySerializedPresence.Required => false,
                    ActivitySerializedPresence.Optional => true,
                    _ => null
                },
                MayBeNull = owned.IsNullable,
                Representation = owned.Representation,
                ProfileRevision = owned.ProfileRevision
            }, null);
        return new(deferred, null);
    }

    private sealed record MemberReadAnalysis(ActivityDataMemberReadFacts Facts, string? Refusal);

    // The request read of one member, or of the whole member when the read selects none.
    private static ArgumentValue RequestRead(string memberKey, ActivityDataReadBinding binding, bool member) => member
        ? new(JsonSerializer.SerializeToElement(new { memberKey, memberPath = binding.MemberPath }, options: Elsa.Serialization.Core.JsonBaseline.Options), ActivityDataReadRoles.WorkflowRequestMember)
        : new(JsonSerializer.SerializeToElement(new { memberKey, path = binding.Path }, options: Elsa.Serialization.Core.JsonBaseline.Options), "WorkflowRequest");

    // A member read is admitted wherever the whole read of its source is.
    private async ValueTask<ActivityBindingConversionPreview?> PreviewConversion(Request context, ArgumentState input,
        ActivityDataSelectionTargetFacts? target, Source? source, ActivityDataReadBinding binding, CancellationToken ct)
    {
        if (conversionPreviewer is null || binding is not { Role: "ActivityResult", IsDirect: true } ||
            source is not { Binding: not null, Type: { } type, Version: { } version, Projection: { } projection } || source.IsSensitive == true || source.IsCredential == true ||
            input.IsSensitive == true || target is null || target.IsSensitive == true || target.IsCredential == true ||
            target.Constraint is not null && !target.Constraint.AllowedExpressionTypes.Contains(binding.Role, StringComparer.OrdinalIgnoreCase))
            return null;
        var shape = await ResultShape(context, version, projection, ct);
        if (shape is { State: ActivitySerializedShapeState.Unavailable } or { IsSensitive: true } or { IsCredential: true } ||
            shape?.Type is { } shapeType && shapeType != type)
            return null;
        var representation = source.Representation ?? shape?.Representation ?? ValueRepresentationDefaults.Infer(new(type.Alias, type.CollectionKind));
        return conversionPreviewer.Preview(type, representation, target.Type, input.Conversion);
    }

    private static string? ConstraintRole(string? expressionType) => expressionType switch
    {
        _ when StringComparer.OrdinalIgnoreCase.Equals(expressionType, ActivityDataReadRoles.ActivityResultMember) => "ActivityResult",
        _ when StringComparer.OrdinalIgnoreCase.Equals(expressionType, ActivityDataReadRoles.VariableMember) => "Variable",
        _ when StringComparer.OrdinalIgnoreCase.Equals(expressionType, ActivityDataReadRoles.WorkflowRequestMember) => "WorkflowRequest",
        _ when StringComparer.OrdinalIgnoreCase.Equals(expressionType, ActivityDataReadRoles.InputMember) => "Input",
        _ => expressionType
    };

    private async ValueTask<ActivitySerializedShape> Shape(Source source, ActivityDataSelectionDocument document,
        ImmutableArray<string> memberPath, ActivitySerializedShapeLimits limits, CancellationToken ct, bool includeDeclaredMembers = false)
    {
        ct.ThrowIfCancellationRequested();
        if (source.ReasonCode == "LegacyRequestPath") return Unknown(null, document.ContractRevision, "LegacyRequestPath");
        ActivitySerializedShape? owned = null;
        foreach (var provider in shapeSources)
        {
            var candidate = source.Version is not null
                ? await provider.DescribeResultAsync(source.Version, source.Projection!, memberPath, limits, ct)
                : source.Type is not null
                    ? await provider.DescribeDeclaredTypeAsync(source.Type, $"{document.ContractRevision}/{source.Id}", memberPath, limits, ct)
                    : null;
            if (candidate is null) continue;
            if (owned is not null) throw new InvalidOperationException("More than one serialized-shape source owns the admitted data contract.");
            owned = candidate;
        }
        // A Declared shape is advisory authoring help. Unless the query opts in, it gets the answer a declared type
        // had before it was described: unbound, without members, typed only as the whole value.
        if (owned is { State: ActivitySerializedShapeState.Declared } && !includeDeclaredMembers)
            owned = Unknown(memberPath.IsDefaultOrEmpty ? owned.Type : null, owned.SourceContractRevision, "activity.shape.serialization-profile-unbound")
                with { IsSensitive = owned.IsSensitive, IsCredential = owned.IsCredential };
        var shape = owned ?? Unknown(memberPath.IsDefaultOrEmpty ? source.Type : null, document.ContractRevision, "NoMetadataOwner");
        return shape with { IsNullable = memberPath.IsDefaultOrEmpty ? source.IsNullable ?? shape.IsNullable : shape.IsNullable,
            IsSensitive = source.IsSensitive == true ? true : shape.IsSensitive,
            IsCredential = source.IsCredential == true ? true : shape.IsCredential };
    }

    private async ValueTask<string?> ParameterPathRefusal(Source source, ActivityDataSelectionDocument document,
        ImmutableArray<string> path, ActivitySerializedShape selected, CancellationToken ct)
    {
        if (selected.ReasonCode is "activity.shape.member-not-declared" or "activity.shape.member-parent-not-object")
            return "ActivityData/UnknownMember";
        return await IsProtected(source, document, path, ct) ? "ActivityData/ProtectedSource" : null;
    }

    // A public leaf below a protected parent stays protected. All queries are bounded, metadata-only and use the
    // same authorized source, not authored language or a runtime value.
    private async ValueTask<bool> IsProtected(Source source, ActivityDataSelectionDocument document, ImmutableArray<string> path, CancellationToken ct)
    {
        for (var length = 0; length <= path.Length; length++)
            if (await Shape(source, document, path[..length], new(0, 0), ct) is { IsSensitive: true } or { IsCredential: true })
                return true;
        return false;
    }

    private async ValueTask<ActivitySerializedShape?> ResultShape(Request context, IActivityDefinitionVersion version, string projection, CancellationToken ct)
    {
        if (context.ResultShapes.TryGetValue((version.Id, projection), out var cached)) return cached;
        ActivitySerializedShape? owned = null;
        foreach (var provider in shapeSources)
        {
            var candidate = await provider.DescribeResultAsync(version, projection, [], new(0, 0), ct);
            if (candidate is null) continue;
            if (owned is not null) throw new InvalidOperationException("More than one serialized-shape source owns the admitted data contract.");
            owned = candidate;
        }
        return context.ResultShapes[(version.Id, projection)] = owned;
    }

    private IReadOnlyList<VisibleVariable> Visible(Request context, ActivityDataSelectionGraph.Location consumer)
    {
        if (!context.Variables.TryGetValue(consumer.Node.NodeId, out var visible))
            context.Variables[consumer.Node.NodeId] = visible = context.WholeVisibility is { } visibility
                ? visibility.GetVisibleVariables(consumer.Node.NodeId)
                : variables.GetVisibleVariables(context.Document.Variables, context.Document.RootActivity, consumer.Node.NodeId, context.MaxDepth);
        return visible;
    }

    private static string NormalizeScope(ActivityDataSelectionDocument document, string? scope) =>
        string.IsNullOrWhiteSpace(scope) || scope == "workflow" || document.ResourceKind == "ActivityDefinition" && scope == "activity-graph"
            ? VariableReference.WorkflowScopeId : scope;
    private static string AuthoredScope(ActivityDataSelectionDocument document, string scope) =>
        document.ResourceKind == "ActivityDefinition" && scope == VariableReference.WorkflowScopeId ? "activity-graph" : scope;
    private static bool RequiresReturn(ActivityDataSelectionGraph.Location producer) => producer.Node.Structure?.Kind is
        "elsa.sequence.structure" or "elsa.parallel.structure" or "elsa.flowchart.structure";
    private static string Path(ActivityDataSelectionGraph.Location location, string key) => $"{location.Node.NodeId}/inputs/{key}";
    private static bool Valid(ActivityDataSelectionQuery query) =>
        (query.ExpressionType is null || !string.IsNullOrWhiteSpace(query.ExpressionType) && query.ExpressionType.Length <= 128) && query.Skip is >= 0 and <= 10000 && query.Take is >= 1 and <= 100
        && (query.Search?.Length ?? 0) <= 256 && !query.MemberPath.IsDefault && (query.MemberPath.IsEmpty || ActivityDataMemberPath.IsWithinBounds(query.MemberPath))
        && query.ShapeLimits is { MaximumDepth: >= 0 and <= 16, MaximumMembers: >= 0 and <= 512 };
    private static ActivitySerializedShape Unknown(TypeReference? type, string revision, string reason) =>
        new(ActivitySerializedShapeState.Unknown, ActivitySerializedValueKind.Unknown, type, revision, "", "") { ReasonCode = reason };
    private static ActivityDataInputConstraint? Intersect(IReadOnlyList<ActivityDataInputConstraint> constraints)
    {
        if (constraints.Count == 0) return null;
        var allowed = constraints[0].AllowedExpressionTypes.Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var constraint in constraints.Skip(1)) allowed = allowed.Intersect(constraint.AllowedExpressionTypes, StringComparer.OrdinalIgnoreCase);
        return constraints.Count == 1 ? constraints[0] : new(string.Join("+", constraints.Select(item => item.Owner)),
            [.. allowed], "ActivityData/SourceRestricted", "The selected source does not satisfy all owning input restrictions.");
    }
    private ActivityDataSelectionAnalysis Result(ActivityDataSelectionDocument document, ActivityDataSelectionTargetFacts? target,
        ImmutableArray<ActivityDataSelectionSourceFacts> sources, IEnumerable<ValidationError> findings, bool hasMore = false) =>
        new(document.ContractRevision, target, sources, [.. findings.DistinctBy(finding => (finding.Path, finding.Type))], hasMore)
        {
            MemberReadsEnabled = options.Value.MemberReads,
            ExpressionParametersEnabled = true
        };
    private sealed record Source(string Id, string DisplayName, string? ScopeId, ArgumentValue? Binding,
        ActivityChildResultAvailability Availability, TypeReference? Type, IActivityDefinitionVersion? Version, string? Projection,
        bool? IsNullable, bool? IsSensitive, bool? IsCredential, string? ReasonCode = null)
    {
        public ValueRepresentation? Representation { get; init; }
        public ActivityResultExpressionParameterBinding? ActivityResultSource { get; init; }
        public ExpressionParameterBinding? ParameterSource { get; init; }
        /// <summary>What is known about the selected member, for an admitted member read of an activity result.</summary>
        public ActivityDataMemberReadFacts? MemberRead { get; init; }
    }
    private sealed class Request(ActivityDataSelectionDocument document, ActivityDataSelectionGraph graph, int maxDepth)
    {
        public ActivityDataSelectionDocument Document { get; } = document;
        public ActivityDataSelectionGraph Graph { get; } = graph;
        public int MaxDepth { get; } = maxDepth;
        public Dictionary<ActivityDataSelectionTarget, ActivityDataSelectionTargetFacts?> Targets { get; } = [];
        public Dictionary<string, IReadOnlyList<VisibleVariable>> Variables { get; } = new(StringComparer.Ordinal);
        public ScopedVariableVisibility? WholeVisibility { get; set; }
        public HashSet<ActivityDataSelectionTarget> ConnectionTargets { get; } = [];
        public DeclaredInputIndex InputIndex { get; } = new(document.Inputs);
        public bool WorkflowBoundary { get; } = document.ResourceKind is "Workflow" or "WorkflowDefinition";
        public Dictionary<string, InputDefinition[]> RequestInputs { get; } = document.Inputs
            .GroupBy(input => document.ResourceKind is "Workflow" or "WorkflowDefinition" ? input.Name : input.ReferenceKey, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        public Dictionary<(string VersionId, string Projection), ActivitySerializedShape?> ResultShapes { get; } = [];
    }

    /// <summary>Defends the single response budget even when a contribution returns more than requested.</summary>
    private sealed class ShapeBudget(int remaining, int maximumDepth)
    {
        public int Remaining { get; private set; } = remaining;
        public ActivitySerializedShape Bound(ActivitySerializedShape shape, int depth = 0)
        {
            var members = ImmutableArray.CreateBuilder<ActivitySerializedMember>();
            var truncated = false;
            foreach (var member in shape.Members)
            {
                if (depth >= maximumDepth || Remaining == 0) { truncated = true; break; }
                Remaining--;
                members.Add(member with { Shape = Bound(member.Shape, depth + 1) });
            }
            ActivitySerializedShape? Child(ActivitySerializedShape? child)
            {
                if (child is null) return null;
                if (depth >= maximumDepth || Remaining == 0) { truncated = true; return null; }
                Remaining--;
                return Bound(child, depth + 1);
            }
            var element = Child(shape.Element);
            var mapValue = Child(shape.MapValue);
            return shape with { Members = members.ToImmutable(), Element = element, MapValue = mapValue,
                // A truncated Declared shape stays Declared: its members remain advisory, never trusted as known.
                State = truncated && shape.State != ActivitySerializedShapeState.Declared ? ActivitySerializedShapeState.Truncated : shape.State,
                ReasonCode = truncated ? "ResponseLimit" : shape.ReasonCode };
        }
    }
}
