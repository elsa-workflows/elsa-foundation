using System.Text.Json;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Http;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

internal static partial class Compiled
{
    internal static Native.Workflow MapRegisteredHttp(WorkflowExecutable executable)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        return NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null,
            activityRegistry: FixtureActivityRegistry(KernelHostCapabilities.All, [HttpSource(services)]));
    }

    internal static Native.NativeExecutionModel HttpModel(Native.Workflow workflow, IServiceProvider services)
    {
        var runner = new RegisteredLeafInvocation(null);
        return new(new Native.WorkflowRegistry().Add(workflow), new Native.NativeExecutionOptions
        {
            RunRegisteredLeaf = (call, token) => runner.RunAsync(services, call, token)
        });
    }

    internal static ServiceProvider HttpServices(HttpMessageHandler handler)
    {
        var services = new ServiceCollection();
        new KernelActivitiesHttpFeature().ConfigureServices(services);
        services.AddSingleton<IHttpClientFactory>(new HttpClientFixture(handler));
        return services.BuildServiceProvider();
    }

    internal static LegacyActivitySource HttpSource(IServiceProvider services)
    {
        var module = new ServiceCollection();
        new KernelActivitiesHttpFeature().ConfigureServices(module);
        return new LegacyActivitySource(
            module.Where(service => service.ImplementationInstance is RuntimeActivityRegistration registration &&
                    registration.ActivityType == typeof(Elsa.Activities.Http.Activities.SendHttpRequest))
                .Select(service => (RuntimeActivityRegistration)service.ImplementationInstance!),
            services);
    }

    internal static ExecutableNode SendHttp(string id, RuntimeInputBinding[]? inputs = null, RuntimeOutputCapture[]? captures = null)
    {
        const string key = Types.SendHttpRequest;
        const string version = "1.0.0";
        var kind = typeof(ClrActivityDescriptor).FullName!;
        var payload = JsonSerializer.SerializeToElement(new { typeAlias = key });
        var result = new ActivityResultContract(new ValueTypeDescriptor("Object"), false, ActivityValuePolicy.Default,
        [
            new("StatusCode", "statusCode", new ValueTypeDescriptor("Int32"), false, ActivityValuePolicy.Default),
            new("ResponseBody", "responseBody", new ValueTypeDescriptor("String"), false, ActivityValuePolicy.Default),
            new("ResponseHeaders", "responseHeaders", new ValueTypeDescriptor("Object"), false, ActivityValuePolicy.Default)
        ]);
        var contract = new ActivityContract(key, version, kind, payload, [], result, [], new ActivityActivationRequirement(kind, key));
        return new ExecutableNode(id, id, key, version,
            new RuntimeActivityDescriptor(WellKnownRuntimeActivityConsumers.ClrActivity, "1", payload),
            (inputs ?? []).ToDictionary(input => input.InputKey, StringComparer.Ordinal),
            (captures ?? []).ToDictionary(capture => capture.OutputName, StringComparer.Ordinal),
            new Dictionary<string, string>(), activityContract: contract);
    }

    private sealed class HttpClientFixture(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(handler, disposeHandler: false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    }
}
