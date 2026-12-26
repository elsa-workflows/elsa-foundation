using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using Elsa.Activities.Http;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Microsoft.Extensions.DependencyInjection;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.TestSupport;

public static partial class Compiled
{
    public static Native.Workflow MapRegisteredHttp(WorkflowExecutable executable)
    {
        var collection = new ServiceCollection();
        new KernelActivitiesHttpFeature().ConfigureServices(collection);
        using var services = collection.BuildServiceProvider();
        return NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null,
            activityRegistry: FixtureActivityRegistry(KernelHostCapabilities.All, additional: [SendHttpRegistration(services)]));
    }

    public static Native.NativeExecutionModel HttpModel(Native.Workflow workflow, IServiceProvider services)
    {
        var runner = new RegisteredLeafInvocation();
        return new(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => runner.RunAsync(services, call, token)
        });
    }

    public static ServiceProvider HttpServices(HttpMessageHandler handler)
    {
        var services = new ServiceCollection();
        new KernelActivitiesHttpFeature().ConfigureServices(services);
        services.AddSingleton<IHttpClientFactory>(new HttpClientFixture(handler));
        return services.BuildServiceProvider();
    }

    public static Elsa.Activities.ActivityRegistration SendHttpRegistration(IServiceProvider services) =>
        services.GetServices<Elsa.Activities.ActivityRegistration>().Single(registration => registration.Descriptor.Type == Types.SendHttpRequest);

    public static ExecutableNode SendHttp(string id, RuntimeInputBinding[]? inputs = null, RuntimeOutputCapture[]? captures = null,
        bool requireResponseMembers = false)
    {
        const string key = Types.SendHttpRequest;
        var version = VersionOf(key);
        var kind = Elsa.Activities.ActivityRegistry.CatalogConsumer;
        var payload = JsonSerializer.SerializeToElement(new { type = key });
        var result = new ActivityResultContract(new ValueTypeDescriptor("Object"), false, ActivityValuePolicy.Default,
        [
            new("StatusCode", "statusCode", ResultType(typeof(int?)), requireResponseMembers, ActivityValuePolicy.Default),
            new("ResponseBody", "responseBody", ResultType(typeof(string)), requireResponseMembers, ActivityValuePolicy.Default),
            new("ResponseHeaders", "responseHeaders", ResultType(typeof(IDictionary<string, string[]>)), requireResponseMembers, ActivityValuePolicy.Default)
        ]);
        var contract = new ActivityContract(key, version, kind, payload, [], result, [], new ActivityActivationRequirement(kind, key));
        return new ExecutableNode(id, id, key, version,
            new RuntimeActivityDescriptor(Elsa.Activities.ActivityRegistry.CatalogConsumer, "1", payload),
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
