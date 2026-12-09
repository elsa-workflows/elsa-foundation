using Elsa.Activities.Runtime.Core.Models;
using Elsa.Workflows.Publishing;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class KernelPublicationReadinessTests
{
    [Theory]
    [InlineData(false, "Missing", "Missing", "activity.runtime.consumer-missing", 3)]
    [InlineData(true, "UnsupportedSchema", "Available", "activity.runtime.consumer-schema-unsupported", 1)]
    public void Publishing_reports_intrinsic_support_only_for_selected_Kernel_Hosting(bool selectKernelHosting,
        string unknownSchemaStatus, string intrinsicStatus, string diagnosticCode, int diagnosticCount)
    {
        // A kernel host runs the intrinsics of a reusable activity's body: Set, Correlate and Set Name (schema 1, spec 1244)
        // and the Set Output of a declared output (the activity-output schema). Any other schema stays refused.
        var services = new ServiceCollection();
        new WorkflowsPublishingFeature().ConfigureServices(services);
        if (selectKernelHosting)
            new WorkflowsRuntimeKernelHostingFeature
            {
                SqlitePath = Path.Combine(Path.GetTempPath(), $"kernel-readiness-{Guid.NewGuid():N}.db")
            }.ConfigureServices(services);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var readiness = scope.ServiceProvider.GetRequiredService<IActivityPublicationReadiness>();
        RuntimeRequirement[] requirements =
        [
            new(WellKnownRuntimeActivityConsumers.Intrinsic, RuntimeActivityDescriptor.InitialSchemaVersion),
            new(WellKnownRuntimeActivityConsumers.Intrinsic, WorkflowIntrinsicDescriptorSchemas.ActivityOutput),
            new(WellKnownRuntimeActivityConsumers.Intrinsic, "unknown")
        ];

        var statuses = readiness.RuntimeReadiness(requirements).Select(item => item.Status);
        var diagnostics = readiness.ReadinessDiagnostics(new("ActivityDraft", "draft"), requirements, []);
        Assert.Equal([intrinsicStatus, intrinsicStatus, unknownSchemaStatus], statuses);
        Assert.Equal(Enumerable.Repeat(diagnosticCode, diagnosticCount), diagnostics.Select(diagnostic => diagnostic.Code));
    }
}
