using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Elsa.Architecture.Tests;

/// <summary>Compiles just the synthetic rotation contract. This is not a production generator.</summary>
internal sealed class EmbeddedOperationsGenerator : IIncrementalGenerator
{
    private static readonly DiagnosticDescriptor InvalidPolicy = new("ROTATE001", "Choose one permission policy",
        "'{0}' must declare one nonempty permission or allow anonymous access", "Fixture", DiagnosticSeverity.Error, true);

    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.RegisterSourceOutput(context.CompilationProvider, Generate);

    private static void Generate(SourceProductionContext context, Compilation compilation)
    {
        var contract = compilation.GetTypeByMetadataName("Rotation.ISecretAdministration")!;
        var permission = compilation.GetTypeByMetadataName("Rotation.RequirePermissionAttribute");
        var anonymous = compilation.GetTypeByMetadataName("Rotation.AllowAnonymousAttribute");
        var includeAttempt = Has(contract, compilation.GetTypeByMetadataName("Rotation.GenerateTryAttribute"));
        string? check = null;
        var valid = true;

        foreach (var method in contract.GetMembers().OfType<IMethodSymbol>())
        {
            var permissions = method.GetAttributes().Where(attribute =>
                SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, permission)).ToArray();
            var allowAnonymous = Has(method, anonymous);
            var name = permissions.Length == 1 ? permissions[0].ConstructorArguments.FirstOrDefault().Value as string : null;
            if (allowAnonymous ? permissions.Length != 0 : string.IsNullOrWhiteSpace(name))
            {
                context.ReportDiagnostic(Diagnostic.Create(InvalidPolicy, method.Locations[0], method));
                valid = false;
                continue;
            }

            if (method.Name == "RotateAsync" && method.Arity == 0 &&
                method.Parameters is [{ RefKind: RefKind.None } input, { RefKind: RefKind.None } token] &&
                SymbolEqualityComparer.Default.Equals(input.Type, compilation.GetTypeByMetadataName("Elsa.Architecture.Tests.RotationInput")) &&
                SymbolEqualityComparer.Default.Equals(token.Type, compilation.GetTypeByMetadataName("System.Threading.CancellationToken")))
                check = allowAnonymous ? "RotationGrant.Granted" : $"policy.Check({SymbolDisplay.FormatLiteral(name!, true)}, input)";
        }

        if (!valid || check is null)
            return;

        context.AddSource("ProtectedRotation.g.cs", $$"""
            using System.Threading;
            using System.Threading.Tasks;
            using Elsa.Architecture.Tests;

            namespace Rotation;

            public partial interface ISecretAdministration
            {
                IRotationPreview Can { get; }
                {{(includeAttempt ? "IRotationAttempt Try { get; }" : "")}}
            }

            public interface IRotationPreview
            {
                Task<bool> RotateAsync(RotationInput input, CancellationToken cancellationToken);
            }

            {{(includeAttempt ? AttemptContract : "")}}

            internal sealed class ProtectedRotation(RotationPolicy policy, IRotationImplementation implementation)
                : ISecretAdministration, IRotationPreview{{(includeAttempt ? ", IRotationAttempt" : "")}}
            {
                public IRotationPreview Can => this;

                private RotationGrant Check(RotationInput input) => {{check}};

                public Task<string> RotateAsync(RotationInput input, CancellationToken cancellationToken) =>
                    Check(input) switch
                    {
                        RotationGrant.Granted => implementation.RotateAsync(input, cancellationToken),
                        RotationGrant.Unauthenticated => throw new RotationUnauthenticatedException(),
                        _ => throw new RotationDeniedException()
                    };

                Task<bool> IRotationPreview.RotateAsync(RotationInput input, CancellationToken cancellationToken) =>
                    Task.FromResult(Check(input) == RotationGrant.Granted);

                {{(includeAttempt ? AttemptImplementation : "")}}
            }
            """);
    }

    private static bool Has(ISymbol symbol, INamedTypeSymbol? attribute) =>
        symbol.GetAttributes().Any(value => SymbolEqualityComparer.Default.Equals(value.AttributeClass, attribute));

    private const string AttemptContract = """
        public interface IRotationAttempt
        {
            Task<RotationAttempt> RotateAsync(RotationInput input, CancellationToken cancellationToken);
        }
        """;

    private const string AttemptImplementation = """
        public IRotationAttempt Try => this;

        async Task<RotationAttempt> IRotationAttempt.RotateAsync(RotationInput input, CancellationToken cancellationToken)
        {
            var grant = Check(input);
            if (grant != RotationGrant.Granted)
                return new RotationAttempt(grant);
            var revision = await implementation.RotateAsync(input, cancellationToken);
            return new RotationAttempt(grant, revision);
        }
        """;
}
