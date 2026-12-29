using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Elsa.Architecture.Analyzers;

/// <summary>Checks resolved references. An import alone says nothing about which operation was used.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CapabilityBoundaryAnalyzer : DiagnosticAnalyzer
{
    // Keep legacy findings available to the IDE and compiler error log. The change report
    // distinguishes new violations without printing the full backlog on every build.
    private static readonly DiagnosticDescriptor PrivateReference = Rule("ELSAARCH001",
        "Reference to a private capability implementation",
        "'{0}' uses private implementation '{1}'. Use the owning capability's supported service");
    private static readonly DiagnosticDescriptor EndpointReference = Rule("ELSAARCH002",
        "Reference to another capability's HTTP endpoint",
        "'{0}' uses HTTP endpoint '{1}'. Call the supported service in Core");
    private static readonly DiagnosticDescriptor StandaloneRole = Rule("ELSAARCH003",
        "Standalone type name describes only a role",
        "'{0}' names only a role. Include the operation name and check stored and external identities before renaming");
    private static readonly DiagnosticDescriptor UnknownOwner = Rule("ELSAARCH004",
        "Cannot establish the owner of a capability dependency",
        "Review the owners of '{0}' and '{1}'. Align their namespaces with their projects and capabilities");

    private static DiagnosticDescriptor Rule(string id, string title, string message) =>
        new(id, title, message, "Architecture", DiagnosticSeverity.Info, isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(PrivateReference, EndpointReference, StandaloneRole, UnknownOwner);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(CheckName, SymbolKind.NamedType);
        context.RegisterCompilationStartAction(start =>
        {
            var options = start.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
            var root = options.TryGetValue("build_property.RootNamespace", out var value)
                ? value : start.Compilation.AssemblyName!;
            var minimal = start.Compilation.GetTypeByMetadataName("MinimalEndpoints.ApiEndpointBase");
            var fast = start.Compilation.GetTypeByMetadataName("FastEndpoints.BaseEndpoint");
            start.RegisterSemanticModelAction(model => CheckReferences(model, root, minimal, fast));
        });
    }

    private static void CheckName(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.ContainingType is null && type.Name is "Endpoint" or "Request" or "Response" or "Handler" or "Validator")
            context.ReportDiagnostic(Diagnostic.Create(StandaloneRole, type.Locations[0], type));
    }

    private static void CheckReferences(SemanticModelAnalysisContext context, string root,
        INamedTypeSymbol? minimal, INamedTypeSymbol? fast)
    {
        var model = context.SemanticModel;
        var cancellationToken = context.CancellationToken;
        var tree = model.SyntaxTree.GetRoot(cancellationToken);
        // Keep the first use of each edge in source order. Qualified names, constructors and method calls
        // can all bind to the same implementation within one statement.
        var seen = new HashSet<(string Rule, string Caller, string Target)>();
        foreach (var node in tree.DescendantNodes(node => node is not UsingDirectiveSyntax))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node is BaseObjectCreationExpressionSyntax or ConstructorInitializerSyntax or PrimaryConstructorBaseTypeSyntax &&
                model.GetSymbolInfo(node, cancellationToken).Symbol is IMethodSymbol constructor &&
                (node is ImplicitObjectCreationExpressionSyntax || IsRestricted(constructor)))
                Check(node, constructor);

            if (node is SimpleBaseTypeSyntax baseType &&
                ImplicitBaseConstructor(model, baseType, cancellationToken) is { } implicitConstructor)
                Check(baseType, implicitConstructor);

            if (node is not (SimpleNameSyntax or ElementAccessExpressionSyntax or ElementBindingExpressionSyntax))
                continue;
            var name = node;
            var symbol = model.GetSymbolInfo(name, cancellationToken).Symbol;
            if (symbol is INamedTypeSymbol or IMethodSymbol or IFieldSymbol or IPropertySymbol or IEventSymbol)
                Check(name, symbol);
            if (symbol is IPropertySymbol property && property.DeclaredAccessibility == Accessibility.Public &&
                RestrictedAccessor(model, name, property, cancellationToken) is { } accessor)
                Check(name, accessor);

            // The type arguments of an alias are not spelled at its use site.
            if (name is IdentifierNameSyntax identifier && symbol is INamedTypeSymbol { IsGenericType: true } or IArrayTypeSymbol &&
                model.GetAliasInfo(identifier, cancellationToken)?.Target is ITypeSymbol alias)
                foreach (var argument in TypeArguments(alias))
                    Check(name, argument);
        }

        void Check(SyntaxNode name, ISymbol symbol)
        {
            var target = (symbol as INamedTypeSymbol ?? symbol.ContainingType)?.OriginalDefinition;
            if (target is null || target.TypeKind == TypeKind.Error || target.IsAnonymousType)
                return;

            var endpoint = IsEndpoint(target, minimal, fast);
            var restriction = AssemblyRestriction(symbol);
            if (!endpoint && restriction is null)
                return;

            var enclosing = model.GetEnclosingSymbol(name.SpanStart, cancellationToken);
            var caller = (enclosing as INamedTypeSymbol ?? enclosing?.ContainingType)?.OriginalDefinition;
            // Inside a nested type's base list the enclosing symbol can still be the outer class.
            if ((caller is null || name is BaseTypeSyntax) && name.Ancestors().FirstOrDefault(node =>
                    node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax) is { } declaration)
                caller = model.GetDeclaredSymbol(declaration, cancellationToken) as INamedTypeSymbol;
            if (caller is null || SymbolEqualityComparer.Default.Equals(caller, target))
                return;

            if (!endpoint && restriction?.DeclaredAccessibility == Accessibility.ProtectedOrInternal &&
                HasProtectedAccess(model, name, caller, restriction, cancellationToken))
                return;

            var sameProject = SymbolEqualityComparer.Default.Equals(caller.ContainingAssembly, target.ContainingAssembly);
            var from = Capability(caller, root);
            var to = sameProject ? Capability(target, root) : null;
            if (sameProject && from != null && to != null)
            {
                if (from == to || (!endpoint && to.Length == 0))
                    return;

                if (!endpoint && SharedExecution(caller.ContainingAssembly.Name, from, to))
                    return;
            }

            if (sameProject && IsCompositionMetadata(model, name, symbol, target, endpoint, cancellationToken))
                return;

            // An assembly grant permits a sibling to compile. It does not tell us whether this use
            // belongs to the same capability (§2.23.3). Ask for review instead of guessing its owner.
            var rule = endpoint && !sameProject ? EndpointReference :
                from is null || to is null ? UnknownOwner :
                endpoint ? EndpointReference : PrivateReference;
            var subject = endpoint || restriction is INamedTypeSymbol ? target : symbol.OriginalDefinition;
            if (seen.Add((rule.Id, caller.ToDisplayString(), subject.ToDisplayString())))
                context.ReportDiagnostic(Diagnostic.Create(rule, name.GetLocation(), caller, subject));
        }
    }

    private static IMethodSymbol? ImplicitBaseConstructor(SemanticModel model, SimpleBaseTypeSyntax baseType,
        CancellationToken cancellationToken)
    {
        if (model.GetTypeInfo(baseType.Type, cancellationToken).Type is not INamedTypeSymbol { TypeKind: TypeKind.Class } parent ||
            !parent.InstanceConstructors.Any(IsRestricted) ||
            baseType.Parent?.Parent is not TypeDeclarationSyntax declaration ||
            model.GetDeclaredSymbol(declaration, cancellationToken) is not INamedTypeSymbol derived)
            return null;

        // An omitted base() prefers an exact overload, then optional parameters, then expanded params.
        var initializer = parent.InstanceConstructors
            .Where(candidate => candidate.Parameters.All(parameter => parameter.IsOptional || parameter.IsParams) &&
                model.Compilation.IsSymbolAccessibleWithin(candidate, derived))
            .OrderBy(candidate => candidate.Parameters.IsEmpty ? 0 : candidate.Parameters.Last().IsParams ? 2 : 1)
            .FirstOrDefault();
        if (!IsRestricted(initializer))
            return null;

        foreach (var constructor in derived.InstanceConstructors)
        {
            if (constructor.IsImplicitlyDeclared && constructor.Parameters.IsEmpty)
                return initializer;
            if (constructor.DeclaringSyntaxReferences.Any(reference =>
                    reference.GetSyntax(cancellationToken) is ConstructorDeclarationSyntax { Initializer: null } or TypeDeclarationSyntax))
                return initializer;
        }
        return null;
    }

    private static SyntaxNode MemberAccess(SyntaxNode name) => name.Parent switch
    {
        MemberAccessExpressionSyntax access when access.Name == name => access,
        MemberBindingExpressionSyntax binding => binding,
        _ => name
    };

    private static IMethodSymbol? RestrictedAccessor(SemanticModel model, SyntaxNode name,
        IPropertySymbol property, CancellationToken cancellationToken)
    {
        if (!IsRestricted(property.GetMethod) && !IsRestricted(property.SetMethod))
            return null;

        var operation = model.GetOperation(MemberAccess(name), cancellationToken);
        while (operation?.Parent is ITupleOperation tuple)
            operation = tuple;
        if (operation?.Parent is INameOfOperation)
            return null;
        var writes = operation?.Parent is IIncrementOrDecrementOperation ||
            operation?.Parent is IAssignmentOperation assignment && assignment.Target == operation;
        if (writes && IsRestricted(property.SetMethod))
            return property.SetMethod;
        if (writes && operation?.Parent is ISimpleAssignmentOperation or IDeconstructionAssignmentOperation)
            return null;
        return IsRestricted(property.GetMethod) ? property.GetMethod : null;
    }

    private static IEnumerable<INamedTypeSymbol> TypeArguments(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
        {
            if (array.ElementType is INamedTypeSymbol element)
                yield return element;
            foreach (var nested in TypeArguments(array.ElementType))
                yield return nested;
        }
        else if (type is INamedTypeSymbol named)
        {
            if (named.ContainingType is { } owner)
                foreach (var nested in TypeArguments(owner))
                    yield return nested;
            foreach (var argument in named.TypeArguments)
            {
                if (argument is INamedTypeSymbol parameter)
                    yield return parameter;
                foreach (var nested in TypeArguments(argument))
                    yield return nested;
            }
        }
    }

    // Wiring a default and supplying JSON metadata need the actual type. Resolving a private
    // service or invoking a member, even inside a registration factory, gets no such exception.
    private static bool IsCompositionMetadata(SemanticModel model, SyntaxNode name,
        ISymbol symbol, INamedTypeSymbol target, bool endpoint, CancellationToken cancellationToken)
    {
        // Only the module's own MapEndpoint<T> argument is metadata. An endpoint call
        // inside a route expression must still be checked.
        if (endpoint)
            return symbol is INamedTypeSymbol &&
                name.FirstAncestorOrSelf<TypeArgumentListSyntax>()?.Parent is GenericNameSyntax methodName &&
                model.GetSymbolInfo(methodName, cancellationToken).Symbol is IMethodSymbol { Name: "MapEndpoint", Arity: 1 } method &&
                method.ContainingAssembly.Name == "MinimalEndpoints" &&
                method.ContainingType.ToDisplayString() == "MinimalEndpoints.ApiEndpointMapper" &&
                SymbolEqualityComparer.Default.Equals(method.TypeArguments[0].OriginalDefinition, target);

        if (name.FirstAncestorOrSelf<AttributeSyntax>() is { } attribute &&
            model.GetSymbolInfo(attribute, cancellationToken).Symbol is IMethodSymbol constructor)
        {
            const string hints = "Elsa.Specifications.PackageManifest.Generator.Hints";
            return constructor.ContainingType.ToDisplayString() == "System.Text.Json.Serialization.JsonSerializableAttribute"
                || (constructor.ContainingNamespace.ToDisplayString() == hints && target.ContainingNamespace.ToDisplayString() == hints);
        }

        if (symbol is not (INamedTypeSymbol or IMethodSymbol { MethodKind: MethodKind.Constructor }))
            return false;

        var invocation = name.FirstAncestorOrSelf<InvocationExpressionSyntax>();
        if (invocation is null || model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol registration ||
            registration.ContainingAssembly.Name != "Microsoft.Extensions.DependencyInjection.Abstractions")
            return false;

        // A type in a cast or pattern inside a factory is an implementation dependency.
        // Only a registration's own generic arguments, typeof values and created defaults are wiring.
        if (!IsRegistrationType(model, name, invocation, cancellationToken))
            return false;

        return registration.ContainingType.ToDisplayString() is
            "Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions" or
            "Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions" or
            "Microsoft.Extensions.DependencyInjection.ServiceDescriptor";
    }

    private static bool IsRegistrationType(SemanticModel model, SyntaxNode name, InvocationExpressionSyntax invocation,
        CancellationToken cancellationToken)
    {
        var parameter = name.AncestorsAndSelf().FirstOrDefault(node =>
            node is TypeArgumentListSyntax or TypeOfExpressionSyntax or BaseObjectCreationExpressionSyntax);
        return parameter switch
        {
            TypeArgumentListSyntax arguments => arguments.Parent == invocation.Expression ||
                arguments.Parent == (invocation.Expression as MemberAccessExpressionSyntax)?.Name,
            TypeOfExpressionSyntax type => type.Parent is ArgumentSyntax argument &&
                argument.Parent == invocation.ArgumentList,
            ObjectCreationExpressionSyntax creation => (creation == name || creation.Type.Span.Contains(name.Span)) &&
                SuppliesDefault(model.GetOperation(creation, cancellationToken), invocation),
            ImplicitObjectCreationExpressionSyntax creation => creation == name &&
                SuppliesDefault(model.GetOperation(creation, cancellationToken), invocation),
            _ => false
        };
    }

    private static bool SuppliesDefault(IOperation? value, InvocationExpressionSyntax invocation)
    {
        // Follow the returned value, never a condition, discarded expression or constructor argument.
        while (value?.Parent is IConversionOperation { OperatorMethod: null } or IParenthesizedOperation ||
               value?.Parent is IConditionalOperation choice && choice.Condition != value)
            value = value.Parent;

        if (value?.Parent is IReturnOperation result)
        {
            var factory = result.Syntax.AncestorsAndSelf().FirstOrDefault(node =>
                node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax);
            return factory is AnonymousFunctionExpressionSyntax { Parent: ArgumentSyntax parameter } &&
                parameter.Parent == invocation.ArgumentList;
        }
        return value?.Parent is IArgumentOperation { Parent: IInvocationOperation call } && call.Syntax == invocation;
    }

    private static bool IsRestricted(ISymbol? symbol) =>
        symbol?.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedAndInternal or Accessibility.ProtectedOrInternal;

    private static ISymbol? AssemblyRestriction(ISymbol symbol)
    {
        var restriction = IsRestricted(symbol) ? symbol : null;
        // An internal type owns the whole dependency, including references to its members.
        for (var current = symbol.ContainingType; current != null; current = current.ContainingType)
        {
            if (current.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedAndInternal)
                return current;
            if (restriction is null && current.DeclaredAccessibility == Accessibility.ProtectedOrInternal)
                restriction = current;
        }
        return restriction;
    }

    // Protected internal permits two access paths. A derived caller can use the protected
    // path on its own instances, but needs assembly access to use an arbitrary base instance.
    private static bool HasProtectedAccess(SemanticModel model, SyntaxNode name, INamedTypeSymbol caller,
        ISymbol member, CancellationToken cancellationToken)
    {
        for (var scope = caller; scope != null; scope = scope.ContainingType)
        {
            if (!DerivesFrom(scope, member.ContainingType))
                continue;
            if (member is IMethodSymbol { MethodKind: MethodKind.Constructor })
                return name is not BaseObjectCreationExpressionSyntax;
            if (member.IsStatic || member is INamedTypeSymbol)
                return true;

            // A delegate invocation has the delegate as its receiver. Check the owning
            // instance of the field or property before following the invocation.
            var access = MemberAccess(name);
            if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary } &&
                access.Parent is InvocationExpressionSyntax call && call.Expression == access)
                access = call;
            var receiver = model.GetOperation(access, cancellationToken) switch
            {
                IMemberReferenceOperation reference => reference.Instance,
                IInvocationOperation invocation => invocation.Instance,
                _ => null
            };
            if (receiver?.Syntax is BaseExpressionSyntax || DerivesFrom(receiver?.Type, scope))
                return true;
        }
        return false;
    }

    private static bool DerivesFrom(ITypeSymbol? type, INamedTypeSymbol parent)
    {
        for (var current = type; current != null; current = current.BaseType)
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, parent.OriginalDefinition))
                return true;
        return false;
    }

    private static bool IsEndpoint(INamedTypeSymbol type, INamedTypeSymbol? minimal, INamedTypeSymbol? fast)
    {
        if (minimal is null && fast is null)
            return false;

        // A framework's generic base class is transport infrastructure, not an operation.
        if (type.IsAbstract && (SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, minimal?.ContainingAssembly) ||
                                SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, fast?.ContainingAssembly)))
            return false;

        for (var parent = type.BaseType; parent != null; parent = parent.BaseType)
            if (SymbolEqualityComparer.Default.Equals(parent, minimal) || SymbolEqualityComparer.Default.Equals(parent, fast))
                return true;
        return false;
    }

    // The first segment owns nested operations and local technical folders. The project root owns shared types.
    private static string? Capability(INamedTypeSymbol type, string root)
    {
        var name = type.ContainingNamespace.ToDisplayString();
        if (name == root)
            return string.Empty;
        if (!name.StartsWith(root + ".", StringComparison.Ordinal))
            return null;
        var start = root.Length + 1;
        var end = name.IndexOf('.', start);
        var first = end < 0 ? name.Substring(start) : name.Substring(start, end - start);
        if (IsExecutionConcern(type.ContainingAssembly.Name, first))
            return first;

        // A legacy technical folder is not itself a capability. Keep the next segment when
        // available, so Endpoints.History and Endpoints.Instances remain distinct owners.
        if (first is not ("Endpoints" or "Controllers" or "Handlers" or "Models" or "Contracts" or
            "Helpers" or "Requests" or "Responses" or "Validators" or "Extensions" or "Services"))
            return first;
        if (end < 0)
            return null;
        var next = name.IndexOf('.', end + 1);
        return next < 0 ? name.Substring(start) : name.Substring(start, next - start);
    }

    // ADR 0103 groups shared state transitions by execution concern. Independent capabilities in
    // these same assemblies are still checked, as are endpoints and cross-assembly dependencies.
    private static bool SharedExecution(string assembly, string from, string to) =>
        IsExecutionConcern(assembly, from) && IsExecutionConcern(assembly, to);

    private static bool IsExecutionConcern(string assembly, string concern) => assembly switch
    {
        "Elsa.Workflows.Engine" => concern is "Actors" or "Commit" or "Durable" or "Jobs" or "Nodes" or
            "Ownership" or "Partitions" or "Starts" or "Turns",
        "Elsa.Actors" => concern is "Addressing" or "Ownership" or "Storage",
        "Elsa.Workflows.Runtime.Graph" => concern is "Contracts" or "Exceptions" or "Internal" or "Models",
        _ => false
    };
}
