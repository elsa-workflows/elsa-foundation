using CShells.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Design.Composition;

[ShellFeature("ActivityComposition", DisplayName = "Activity composition",
    Description = "Inspects execution characteristics of configured activities.",
    DependsOn = new object[] { "ClrActivityReconciliation", "ActivitiesDesignReconciliation", "WorkflowDesignValidations" })]
public sealed class ActivityCompositionFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services) => services.AddActivityComposition();
}
