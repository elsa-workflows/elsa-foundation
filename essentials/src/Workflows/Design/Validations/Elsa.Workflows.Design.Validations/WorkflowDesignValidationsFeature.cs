using CShells.Features;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Events.Core.Contracts;
using Elsa.Events.Core.Extensions;
using Elsa.Expressions.Core.Contracts;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Extensions;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Events;
using Elsa.Workflows.Design.Validations.Handlers;
using Elsa.Workflows.Design.Validations.Internal;
using Elsa.Workflows.Design.Validations.Services;
using Elsa.Workflows.Design.Validations.Validators;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Workflows.Design.Validations;

/// <summary>
/// Activation unit for the workflow-design validations sub-domain. Registers the
/// single <see cref="ExecuteValidations"/> handler for <c>DraftValidating</c> plus the baseline
/// universal validators — unknown-activity-version, unhandled-activity-structure,
/// missing root activity, variable-uniqueness, required-input/output,
/// variable-expression-resolver, value-flow — as <see cref="IDraftValidator"/>
/// implementations. The handler resolves every <see cref="IDraftValidator"/> and aggregates their
/// errors. Activity-specific validators ship in their activity feature by registering
/// their own <see cref="IDraftValidator"/>.
/// </summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Workflows")]
[ManifestFeatureCategory("Design")]
[ManifestFeatureCategory("Validation")]
[ShellFeature(
    name: "WorkflowDesignValidations",
    DisplayName = "Workflow Design Validations",
    Description = "Registers baseline workflow draft validators and validation event handling.",
    DependsOn = new object[] { "Events" }
)]
public class WorkflowDesignValidationsFeature : IShellFeature
{
    /// <summary>
    /// Maximum tree depth the activity-tree walker descends while validating. Bound to
    /// <see cref="WorkflowDesignValidatorOptions.MaxRecursionDepth"/>. Default: 100.
    /// </summary>
    [ManifestSetting(DisplayName = "Maximum recursion depth", Description = "Maximum activity tree depth inspected by workflow draft validation.", Category = "Validation", DefaultValue = "100")]
    public int MaxRecursionDepth { get; set; } = 100;

    /// <summary>
    /// Whether bindings may read one member of an activity result. Bound to
    /// <see cref="WorkflowDesignValidatorOptions.MemberReads"/>. Default: on.
    /// </summary>
    [ManifestSetting(DisplayName = "Member reads", Description = "Lets a binding read one member of an activity result. Turn off while a runtime that cannot run member reads still shares this host's stores.", Category = "Validation", DefaultValue = "true")]
    public bool MemberReads { get; set; } = true;

    public void ConfigureServices(IServiceCollection services)
    {
        services.Configure<WorkflowDesignValidatorOptions>(options =>
        {
            options.MaxRecursionDepth = MaxRecursionDepth;
            options.MemberReads = MemberReads;
        });

        services.AddEventHandler<DraftValidating, ExecuteValidations>();
        services.TryAddEventHandler<InputConstraintsCollecting, CollectInputConstraints>();

        services.AddScopedVariableAuthoring();
        services.AddScoped<ActivityTreeWalker>();
        services.AddScoped<CatalogVersionResolver>();
        services.TryAddScoped<IActivityDataSelectionAnalyzer, ActivityDataSelectionAnalyzer>();
        services.TryAddSingleton<IUnorderedVariableWriteAnalyzer, UnorderedVariableWriteAnalyzer>();
        DataSelectionAnalyzerCompositionCheck.Register(services);
        services.AddScoped<ScopedVariableReferenceRemapper>();
        services.AddScoped<IDraftValidator, UnknownActivityVersionValidator>();
        services.AddScoped<IDraftValidator, ScriptOutcomeValidator>();
        services.TryAddScoped<ScriptVariableReadResolver>();
        services.TryAddScoped<IScriptVariableRenamePlanner, ScriptVariableRenamePlanner>();
        services.TryAddScoped<IScriptBodyWriteAnalyzer, ScriptBodyWriteAnalyzer>();
        services.TryAddScoped<IStepVariableWriteAnalyzer, StepVariableWriteAnalyzer>();
        services.AddScoped<IDraftValidator, ScriptVariableReadValidator>();
        services.AddScoped<IDraftValidator, UnhandledActivityStructureValidator>();
        services.AddScoped<IDraftValidator, StartActivityValidator>();
        services.AddScoped<IDraftValidator, VariableUniquenessValidator>();
        services.AddScoped<IDraftValidator, RequiredInputOutputValidator>();
        services.AddScoped<IDraftValidator, VariableExpressionResolverValidator>();
        services.AddScoped<IDraftValidator, IntrinsicVariableTargetValidator>();
        services.AddScoped<IDraftValidator, ValueFlowValidator>();
        services.TryAddSingleton<IExpressionToolingProviderResolver>(new UnavailableExpressionToolingProviderResolver());
        services.TryAddSingleton<IExpressionDescriptorRegistry>(new EmptyExpressionDescriptorRegistry());
        services.AddScoped<IExpressionDraftSemanticValidator, ExpressionDraftSemanticValidator>();
        services.AddScoped<IDraftValidator, ExpressionDraftValidator>();

        // The credential-literal rule: one validator, which every admitting writer of workflow state
        // (the Design API callers, the git exporter, the Elsa 3 collection import) reaches as
        // ICredentialLiteralValidator, also contributed to DraftValidating so the validation panel reports it and file reconciliation, which runs the whole gate, refuses it.
        // Publication does not take it: its compiler applies the same predicate, CredentialInputBinding.IsAccepted.
        services.AddScoped<CredentialLiteralValidator>();
        services.AddScoped<ICredentialLiteralValidator>(sp => sp.GetRequiredService<CredentialLiteralValidator>());
        services.AddScoped<IDraftValidator>(sp => sp.GetRequiredService<CredentialLiteralValidator>());
        CredentialLiteralValidatorCompositionCheck.Register(services);
    }

    private sealed class UnavailableExpressionToolingProviderResolver : IExpressionToolingProviderResolver
    {
        public IExpressionToolingProvider? Find(string expressionType) => null;
    }

    /// <summary>
    /// Stands in when the Expressions module is not composed, so draft validation still resolves. It knows
    /// no expression type, which keeps every authored type out of the text-tooling class.
    /// </summary>
    private sealed class EmptyExpressionDescriptorRegistry : IExpressionDescriptorRegistry
    {
        public void Add(IExpressionDescriptor descriptor)
        {
        }

        public void AddRange(IEnumerable<IExpressionDescriptor> descriptors)
        {
        }

        public IEnumerable<IExpressionDescriptor> ListAll() => [];
        public IExpressionDescriptor? Find(Func<IExpressionDescriptor, bool> predicate) => null;
        public IExpressionDescriptor? Find(string type) => null;
    }
}
