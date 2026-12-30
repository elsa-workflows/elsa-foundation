using Elsa.Activities;
using Elsa.Workflows;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Hosting;

/// <summary>The workflows, activities and activation strategies the app added.</summary>
internal sealed class EmbeddedWorkflows
{
    private readonly HashSet<Type> _workflowTypes = [];
    private readonly List<Action<IServiceCollection>> _services = [];

    public IReadOnlyCollection<Type> WorkflowTypes => _workflowTypes;

    public void Add<TWorkflow>() where TWorkflow : class, ICodeFirstWorkflow => _workflowTypes.Add(typeof(TWorkflow));

    public void AddActivity<TActivity>() where TActivity : class, IActivityImplementation =>
        _services.Add(services => services.AddActivity<TActivity>());

    public void AddActivitySource<TSource>() where TSource : class, IActivitySource =>
        _services.Add(services => services.AddActivitySource<TSource>());

    public void AddActivationStrategy<TStrategy>() where TStrategy : class, IWorkflowActivationStrategy =>
        _services.Add(services => services.AddSingleton<IWorkflowActivationStrategy, TStrategy>());

    public void AddTo(IServiceCollection services) => _services.ForEach(add => add(services));

    /// <summary>The activation slot that holds the version new runs use.</summary>
    public const string SlotName = "default";

    /// <summary>The definition id a workflow class is published under.</summary>
    public static string DefinitionId(Type workflowType) => workflowType.FullName!;
}
