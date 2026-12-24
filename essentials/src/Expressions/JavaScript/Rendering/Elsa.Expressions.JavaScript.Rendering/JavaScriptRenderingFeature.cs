using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Expressions.JavaScript.Rendering.Contracts;
using Elsa.Expressions.JavaScript.Rendering.Core.Contracts;
using Elsa.Expressions.JavaScript.Rendering.Core.Models;
using Elsa.Expressions.JavaScript.Rendering.Core.Options;
using Elsa.Expressions.JavaScript.Rendering.Events;
using Elsa.Expressions.JavaScript.Rendering.Handlers;
using Elsa.Expressions.JavaScript.Rendering.Services;
using Elsa.Expressions.JavaScript.Rendering.Contributors;
using Elsa.Events.Core.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Expressions.JavaScript.Rendering;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestExtension("capabilityGroupId", "elsa.javascript-rendering")]
[ManifestFeatureCategory("Expressions")]
[ManifestFeatureCategory("JavaScript")]
[ManifestFeatureCategory("Design")]
[ShellFeature(
    name: "JavaScriptRendering",
    DisplayName = "JavaScript rendering",
    Description = "Builds JavaScript declaration documents for design-time expression rendering."
)]
public class JavaScriptRenderingFeature : IShellFeature
{
    /// <summary>
    /// Additional declarations for non-binding authoring surfaces. The canonical binding-pure
    /// surface is closed by default and therefore exposes no ambient host functions.
    /// </summary>
    public IEnumerable<JavaScriptFunctionDeclaration> FunctionDeclarations { get; set; } = [];

    /// <summary>
    /// Additional type declarations. They are rendered with the common .NET types and also
    /// supply the aliases used when a member's type is rendered.
    /// </summary>
    public IEnumerable<JavaScriptTypeDeclaration> TypeDeclarations { get; set; } = [];

    /// <summary>
    /// Additional variable declarations for non-binding authoring surfaces.
    /// </summary>
    public IEnumerable<JavaScriptVariableDeclaration> VariableDeclarations { get; set; } = [];

    public virtual void ConfigureServices(IServiceCollection services)
    {
        // Snapshot the settings now: the feature is configured once, before the options are first built.
        var functions = FunctionDeclarations.ToArray();
        var types = TypeDeclarations.ToArray();
        var variables = VariableDeclarations.ToArray();

        services.Configure<JavaScriptDeclarationOptions>(options =>
        {
            foreach (var function in functions)
                options.Functions.Add(function);

            foreach (var type in types)
                options.TypeDeclarations.Add(type);

            foreach (var variable in variables)
                options.VariableDeclarations.Add(variable);
        });

        services
            .AddEventHandler<DeclarationsDocumentGenerating, BuildDeclarationsDocument>()
            .AddScoped<IJavaScriptDeclarationContributor, CommonDeclarationContributor>()

            .AddScoped<IJavaScriptDeclarationsDocumentFactory, JavaScriptDeclarationsDocumentFactory>()
            .AddScoped<IJavaScriptDeclarationsDocumentRenderer, JavaScriptTypeDefinitionDocumentRenderer>()
            .AddScoped<IJavaScriptTypeDeclarationFactory, JavaScriptTypeDeclarationFactory>()
            ;
    }
}
