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
    internal static void UseRegisteredHttpActivities(IServiceCollection services)
    {
        var fixtureRegistry = services.Last(service => service.ServiceType == typeof(Elsa.Activities.IActivityRegistry));
        services.Remove(fixtureRegistry);
        services.AddSingleton<Elsa.Activities.IActivityRegistry>(provider =>
        {
            using var scope = provider.CreateScope();
            var prototypes = (Elsa.Activities.IActivityRegistry)fixtureRegistry.ImplementationFactory!(provider);
            var http = scope.ServiceProvider.GetServices<Elsa.Activities.IActivitySource>().OfType<LegacyActivitySource>()
                .SelectMany(source => source.Activities())
                .Where(activity => activity.Descriptor.Type is Types.HttpEndpoint or Types.WriteHttpResponse).ToArray();
            if (http.Length != 2) throw new InvalidOperationException("The HTTP module must register both endpoint activities.");
            return new KernelActivityRegistry(prototypes.All.Where(activity =>
                activity.Descriptor.Type is not (Types.HttpEndpoint or Types.WriteHttpResponse)).Concat(http), [], provider);
        });
    }

    internal static Native.Workflow MapRegisteredHttp(WorkflowExecutable executable)
    {
        var collection = new ServiceCollection();
        new KernelActivitiesHttpFeature().ConfigureServices(collection);
        using var services = collection.BuildServiceProvider();
        return NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null,
            activityRegistry: FixtureActivityRegistry(KernelHostCapabilities.All, [HttpSource(services)]));
    }

    internal static Native.NativeExecutionModel HttpModel(Native.Workflow workflow, IServiceProvider services)
    {
        var runner = new RegisteredLeafInvocation();
        return new(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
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

    internal static ExecutableNode SendHttp(string id, RuntimeInputBinding[]? inputs = null, RuntimeOutputCapture[]? captures = null,
        bool requireResponseMembers = false)
    {
        const string key = Types.SendHttpRequest;
        const string version = "1.0.0";
        var kind = typeof(ClrActivityDescriptor).FullName!;
        var payload = JsonSerializer.SerializeToElement(new { typeAlias = key });
        var result = new ActivityResultContract(new ValueTypeDescriptor("Object"), false, ActivityValuePolicy.Default,
        [
            new("StatusCode", "statusCode", ResultType(typeof(int?)), requireResponseMembers, ActivityValuePolicy.Default),
            new("ResponseBody", "responseBody", ResultType(typeof(string)), requireResponseMembers, ActivityValuePolicy.Default),
            new("ResponseHeaders", "responseHeaders", ResultType(typeof(IDictionary<string, string[]>)), requireResponseMembers, ActivityValuePolicy.Default)
        ]);
        var contract = new ActivityContract(key, version, kind, payload, [], result, [], new ActivityActivationRequirement(kind, key));
        return new ExecutableNode(id, id, key, version,
            new RuntimeActivityDescriptor(WellKnownRuntimeActivityConsumers.ClrActivity, "1", payload),
            (inputs ?? []).ToDictionary(input => input.InputKey, StringComparer.Ordinal),
            (captures ?? []).ToDictionary(capture => capture.OutputName, StringComparer.Ordinal),
            new Dictionary<string, string>(), activityContract: contract);
    }

    private static ValueTypeDescriptor ResultType(Type type) =>
        ValueTypeDescriptor.FromTypeReference(TypeReferenceFactory.FromClrType(type, TypeAliasConvention.CanonicalAlias));

    private sealed class HttpClientFixture(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(handler, disposeHandler: false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    }
}
