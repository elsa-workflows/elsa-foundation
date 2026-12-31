using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Elsa.Architecture.Analyzers;

/// <summary>Generate only the typed forwarding and decision handling. The capability owns its policy.</summary>
[Generator(LanguageNames.CSharp)]
public sealed class ProtectedServiceGenerator : IIncrementalGenerator
{
    private const string Authorization = "Elsa.Foundation.Identity.Core.Authorization.";
    private static readonly DiagnosticDescriptor InvalidPolicy = new("ELSAAUTH001", "Declare one authorization policy",
        "'{0}' must require one nonempty permission or explicitly allow anonymous access", "Authorization", DiagnosticSeverity.Error, true);
    private static readonly DiagnosticDescriptor Unsupported = new("ELSAAUTH002", "Unsupported protected service declaration",
        "'{0}' {1}",
        "Authorization", DiagnosticSeverity.Error, true);

    private static readonly DiagnosticDescriptor Mismatch = new("ELSAAUTH003", "Missing protected operation binding",
        "'{0}' needs a matching implementation method and, for protected calls, a matching AuthorizeAsync overload, including parameter names, order and nullability",
        "Authorization", DiagnosticSeverity.Error, true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var declarations = context.SyntaxProvider.ForAttributeWithMetadataName(Authorization + "ProtectedServiceAttribute",
            static (node, _) => node is InterfaceDeclarationSyntax, static (item, _) => item);
        context.RegisterSourceOutput(declarations, Generate);
    }

    private static void Generate(SourceProductionContext output, GeneratorAttributeSyntaxContext target)
    {
        var service = (INamedTypeSymbol)target.TargetSymbol;
        var arguments = target.Attributes[0].ConstructorArguments;
        if (service.Arity != 0 || service.ContainingType != null || service.ContainingNamespace.IsGlobalNamespace
            || service.IsFileLocal || service.Interfaces.Length != 0 || service.GetMembers().Length == 0
            || service.DeclaringSyntaxReferences.Any(reference =>
                reference.GetSyntax(output.CancellationToken) is not InterfaceDeclarationSyntax declaration
                || !declaration.Modifiers.Any(SyntaxKind.PartialKeyword))
            || arguments.Length != 2 || arguments[0].Value is not INamedTypeSymbol { TypeKind: TypeKind.Interface } implementation
            || arguments[1].Value is not INamedTypeSymbol policy || SymbolEqualityComparer.Default.Equals(service, implementation))
        {
            output.ReportDiagnostic(Diagnostic.Create(Unsupported, service.Locations[0], service.Name,
                "must be a top-level partial interface with its own operations and a separate implementation contract"));
            return;
        }

        var compilation = target.SemanticModel.Compilation;
        var permission = compilation.GetTypeByMetadataName(Authorization + "RequiresPermissionAttribute");
        var anonymous = compilation.GetTypeByMetadataName(Authorization + "AllowAnonymousOperationAttribute");
        var generateTry = compilation.GetTypeByMetadataName(Authorization + "GenerateTryAttribute");
        var decision = compilation.GetTypeByMetadataName(Authorization + "OperationAuthorization");
        var token = compilation.GetTypeByMetadataName("System.Threading.CancellationToken");
        var task = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task");
        var taskOfT = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1");
        var decisionTask = decision == null ? null : taskOfT?.Construct(decision).WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        var names = new HashSet<string>();
        var operations = new List<Operation>();
        foreach (var member in service.GetMembers())
        {
            output.CancellationToken.ThrowIfCancellationRequested();
            // The property or event itself already has a diagnostic.
            if (member is IMethodSymbol { AssociatedSymbol: not null })
                continue;
            if (member is not IMethodSymbol { MethodKind: MethodKind.Ordinary, IsAbstract: true, IsStatic: false,
                    Arity: 0, DeclaredAccessibility: Accessibility.Public, ReturnType: INamedTypeSymbol result } method
                || method.ReturnsByRef || method.ReturnsByRefReadonly || !names.Add(method.Name)
                || result.NullableAnnotation == NullableAnnotation.Annotated
                || method.Name is "Can" or "Try" || !HasSupportedParameters(method, token)
                || !(SymbolEqualityComparer.Default.Equals(result, task)
                    || SymbolEqualityComparer.Default.Equals(result.OriginalDefinition, taskOfT)))
            {
                output.ReportDiagnostic(Diagnostic.Create(Unsupported, member.Locations[0], member.Name,
                    "must be a distinct operation returning a non-null Task or Task<T> with a final CancellationToken"));
                continue;
            }

            if (!TryReadPolicy(method, permission, anonymous, out var key))
            {
                output.ReportDiagnostic(Diagnostic.Create(InvalidPolicy, method.Locations[0], method.Name));
                continue;
            }

            // Equal types alone cannot distinguish a tenant identifier from a resource name.
            if (!Matches(implementation, method.Name, method, result, false)
                || (key != null && (decisionTask == null || !Matches(policy, "AuthorizeAsync", method, decisionTask, true))))
            {
                output.ReportDiagnostic(Diagnostic.Create(Mismatch, method.Locations[0], method.Name));
                continue;
            }

            operations.Add(new Operation(method, result, key, Attributes(method, generateTry).Any()));
        }

        // A missing operation must never result in a partially protected service.
        if (operations.Count != service.GetMembers().Length)
            return;

        var ns = service.ContainingNamespace.ToDisplayString();
        output.AddSource($"{ns}.{service.Name}.g.cs", Render(ns, service, implementation, policy, operations));
    }

    private static bool HasSupportedParameters(IMethodSymbol method, INamedTypeSymbol? token)
    {
        if (method.Parameters.IsEmpty || !SymbolEqualityComparer.Default.Equals(method.Parameters.Last().Type, token))
            return false;

        foreach (var parameter in method.Parameters)
        {
            if (parameter.RefKind != RefKind.None || parameter.IsParams || parameter.Type.IsRefLikeType
                || parameter.Type.TypeKind is TypeKind.Dynamic or TypeKind.Pointer or TypeKind.FunctionPointer)
                return false;

            if (parameter.Ordinal < method.Parameters.Length - 1
                && (SymbolEqualityComparer.Default.Equals(parameter.Type, token) || parameter.IsOptional && !HasNullableDefault(parameter)))
                return false;
        }

        return true;
    }

    private static bool TryReadPolicy(IMethodSymbol method, INamedTypeSymbol? permission, INamedTypeSymbol? anonymous, out string? key)
    {
        key = null;
        var policies = Attributes(method, permission).ToArray();
        var anonymousCount = Attributes(method, anonymous).Count();
        if (anonymousCount > 0)
            return anonymousCount == 1 && policies.Length == 0;
        if (policies.Length != 1)
            return false;

        key = policies[0].ConstructorArguments.FirstOrDefault().Value as string;
        return !string.IsNullOrWhiteSpace(key);
    }

    private static bool Matches(INamedTypeSymbol owner, string name, IMethodSymbol operation, ITypeSymbol result, bool permission)
    {
        var offset = permission ? 1 : 0;
        return owner.GetMembers(name).OfType<IMethodSymbol>().Any(candidate =>
            candidate is { IsStatic: false, Arity: 0, MethodKind: MethodKind.Ordinary }
            && candidate.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal
            && SymbolEqualityComparer.IncludeNullability.Equals(candidate.ReturnType, result)
            && candidate.Parameters.Length == operation.Parameters.Length + offset
            && candidate.Parameters.All(parameter => parameter.RefKind == RefKind.None && !parameter.IsParams)
            && (!permission || candidate.Parameters[0].Type.SpecialType == SpecialType.System_String)
            && operation.Parameters.All(parameter => MatchesParameter(parameter, candidate.Parameters[parameter.Ordinal + offset])));
    }

    private static bool MatchesParameter(IParameterSymbol declared, IParameterSymbol candidate) =>
        declared.Name == candidate.Name && SymbolEqualityComparer.IncludeNullability.Equals(declared.Type, candidate.Type);

    // Generated signatures use '= default'. An explicit null on a nullable reference round-trips exactly.
    private static bool HasNullableDefault(IParameterSymbol parameter) =>
        parameter is { HasExplicitDefaultValue: true, ExplicitDefaultValue: null, NullableAnnotation: NullableAnnotation.Annotated }
        && parameter.Type.IsReferenceType;

    private static IEnumerable<AttributeData> Attributes(IMethodSymbol method, INamedTypeSymbol? attribute) =>
        method.GetAttributes().Where(item => attribute != null && SymbolEqualityComparer.Default.Equals(item.AttributeClass, attribute));

    private static string Display(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier));

    private static string Render(string ns, INamedTypeSymbol service, INamedTypeSymbol implementation, INamedTypeSymbol policy,
        List<Operation> operations)
    {
        var name = service.Name;
        var decorator = "Protected" + (name.StartsWith("I", System.StringComparison.Ordinal) ? name.Substring(1) : name);
        var access = service.DeclaredAccessibility == Accessibility.Public ? "public" : "internal";
        var hasTry = operations.Any(operation => operation.Attempt);
        var constructor = Display(implementation) + " implementation";
        if (operations.Any(operation => operation.RequiresPolicy))
            constructor += ", " + Display(policy) + " policy";
        var code = new StringBuilder().AppendLine("// <auto-generated/>").AppendLine("#nullable enable")
            .AppendLine("using System.Threading.Tasks;")
            .AppendLine("using global::Elsa.Foundation.Identity.Core.Authorization;")
            .AppendLine("using AuthorizationRules = global::Elsa.Foundation.Identity.Core.Authorization.OperationAuthorizationExtensions;")
            .AppendLine($"namespace {ns};")
            .AppendLine($"{access} partial interface {name}")
            .AppendLine("{")
            .AppendLine($"    {name}Permissions Can {{ get; }}");
        if (hasTry)
            code.AppendLine($"    {name}Attempts Try {{ get; }}");
        code.AppendLine("}").AppendLine($"{access} interface {name}Permissions").AppendLine("{");
        foreach (var operation in operations)
            code.AppendLine($"    Task<bool> {operation.Signature};");
        code.AppendLine("}");
        if (hasTry)
        {
            code.AppendLine($"{access} interface {name}Attempts").AppendLine("{");
            foreach (var operation in operations.Where(operation => operation.Attempt))
                code.AppendLine($"    Task<{operation.AttemptType}> {operation.Signature};");
            code.AppendLine("}");
        }

        code.AppendLine($"internal sealed class {decorator}({constructor})")
            .AppendLine($"    : {name}, {name}Permissions{(hasTry ? ", " + name + "Attempts" : "")}")
            .AppendLine("{")
            .AppendLine($"    public {name}Permissions Can => this;");
        if (hasTry)
            code.AppendLine($"    public {name}Attempts Try => this;");
        foreach (var operation in operations)
            operation.WriteTo(code, name);
        return code.AppendLine("}").ToString();
    }

    private sealed class Operation(IMethodSymbol method, INamedTypeSymbol result, string? permission, bool attempt)
    {
        public bool Attempt => attempt;
        public bool RequiresPolicy => permission != null;
        public string Signature => $"@{method.Name}({string.Join(", ", method.Parameters.Select(parameter =>
            Display(parameter.Type) + " @" + parameter.Name + (parameter.IsOptional ? " = default" : "")))})";
        public string AttemptType => result.Arity == 0 ? "OperationAuthorization" : $"AuthorizationAttempt<{Display(result.TypeArguments[0])}>";

        public void WriteTo(StringBuilder code, string contract)
        {
            var parameters = string.Join(", ", method.Parameters.Select((parameter, index) => Display(parameter.Type) + " arg" + index));
            var args = string.Join(", ", method.Parameters.Select((_, index) => "arg" + index));
            var cancellation = $"arg{method.Parameters.Length - 1}.ThrowIfCancellationRequested();";
            var call = $"await implementation.@{method.Name}({args})";
            var signature = $"@{method.Name}({parameters})";
            var check = $"await Decide{method.Name}({args})";
            code.AppendLine($"    private {(permission == null ? "" : "async ")}Task<OperationAuthorization> Decide{method.Name}({parameters})")
                .AppendLine("    {").AppendLine($"        {cancellation}");
            if (permission == null)
                code.AppendLine("        return Task.FromResult(OperationAuthorization.Granted);");
            else
                code.AppendLine($"        var decision = await policy.AuthorizeAsync({SymbolDisplay.FormatLiteral(permission, true)}, {args});")
                    .AppendLine($"        {cancellation}").AppendLine("        return decision;");
            code.AppendLine("    }")
                .AppendLine($"    async {Display(result)} {contract}.{signature}")
                .AppendLine("    {")
                .AppendLine($"        AuthorizationRules.Demand({check});")
                .AppendLine($"        {(result.Arity == 0 ? "" : "return ")}{call};")
                .AppendLine("    }")
                .AppendLine($"    async Task<bool> {contract}Permissions.{signature} => AuthorizationRules.IsGranted({check});");

            if (!attempt)
                return;
            code.AppendLine($"    async Task<{AttemptType}> {contract}Attempts.{signature}")
                .AppendLine("    {")
                .AppendLine($"        var decision = {check};");
            if (result.Arity == 0)
                code.AppendLine($"        if (AuthorizationRules.IsGranted(decision)) {call};")
                    .AppendLine("        return decision;");
            else
                code.AppendLine($"        if (!AuthorizationRules.IsGranted(decision)) return {AttemptType}.Rejected(decision);")
                    .AppendLine($"        return {AttemptType}.Granted({call});");
            code.AppendLine("    }");
        }
    }
}
