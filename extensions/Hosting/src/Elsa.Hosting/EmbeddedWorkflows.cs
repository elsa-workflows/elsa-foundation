using Elsa.Activities;
using Elsa.Workflows.Design.Core.Authoring;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Hosting;

/// <summary>The workflows and activities the app added.</summary>
internal sealed class EmbeddedWorkflows
{
    private readonly HashSet<Type> _workflowTypes = [];
    private readonly List<Action<IServiceCollection>> _activities = [];

    public IReadOnlyCollection<Type> WorkflowTypes => _workflowTypes;

    public void Add<TWorkflow>() where TWorkflow : class, ICodeFirstWorkflow => _workflowTypes.Add(typeof(TWorkflow));

    public void AddActivity<TActivity>() where TActivity : class, IActivityImplementation =>
        _activities.Add(services => services.AddActivity<TActivity>());

    public void AddActivitiesTo(IServiceCollection services) => _activities.ForEach(add => add(services));

    /// <summary>The activation slot that holds the version new runs use.</summary>
    public const string SlotName = "default";

    /// <summary>The definition id a workflow class is published under.</summary>
    public static string DefinitionId(Type workflowType) => workflowType.FullName!;
}
