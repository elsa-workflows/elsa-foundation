using System.Reflection;
using System.Text.Json;
using Elsa.Decisions.Core;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OperationsFactory = Elsa.Decisions.Design.DecisionsDesignRegistration.OperationsFactory;
using Xunit.Abstractions;

namespace Elsa.Decisions.Design.Tests;

[Trait("Category", "ProtectedOperation")]
public sealed class ProtectedDecisionOperationTests(ITestOutputHelper output)
{
    private const string Project = "modules/Decisions/src/Design/Elsa.Decisions.Design.csproj";
    private static string? Revision => Environment.GetEnvironmentVariable("ELSA_TEST_REVISION");

    [Fact]
    public void The_compiled_administration_contract_and_its_permission_queries_agree()
    {
        var contract = typeof(IDecisionAdministration);
        var methods = contract.GetInterfaces().Append(contract).SelectMany(type => type.GetMethods())
            .Where(method => !method.IsSpecialName && !method.IsStatic).ToArray();
        var operations = methods.Select(method => method.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(operations);
        Assert.Distinct(operations);
        var permissions = typeof(IDecisionAdministrationPermissions);
        Assert.Equal(operations, permissions.GetMethods().Select(method => method.Name).Order(StringComparer.Ordinal));
        foreach (var method in methods)
        {
            var can = permissions.GetMethod(method.Name)!;
            Assert.Equal(typeof(Task<bool>), can.ReturnType);
            Assert.Equal(Parameters(method), Parameters(can));
            Assert.False(method.IsDefined(typeof(GenerateTryAttribute), false));
        }

        static IEnumerable<(string?, Type, bool, object?)> Parameters(MethodInfo method) =>
            method.GetParameters().Select(parameter => (parameter.Name, parameter.ParameterType, parameter.IsOptional, parameter.DefaultValue));

        output.WriteLine("Elsa.ProtectedContract " + JsonSerializer.Serialize(new
        {
            head = Revision, project = Project, contract = contract.FullName, operations, attempts = Array.Empty<string>()
        }));
    }

    public static IEnumerable<object[]> Operations()
    {
        foreach (var method in typeof(IDecisionAdministration).GetMethods().Where(method => !method.IsSpecialName && !method.IsStatic))
        {
            foreach (var replacement in new[] { false, true })
            {
                yield return [method.Name, replacement, 0];
                yield return [method.Name, replacement, 1];
            }

            // A replacement must not receive the call when a later prerequisite is refused.
            for (var index = 2; index <= RequiredFor(method.Name).Length; index++)
                yield return [method.Name, true, index];
        }
    }

    [Theory, MemberData(nameof(Operations))]
    public async Task The_selected_implementation_runs_only_after_the_entry_check(string method, bool replacement, int denyAt)
    {
        var granted = denyAt == 0;
        await using var fixture = await Fixture.Create();
        var caller = fixture.Caller;
        var seed = fixture.Service;
        var asset = await seed.SaveAsync(caller, null, new("create", "Eligibility", Fixture.Xml));
        var id = asset.Id;
        var version = await seed.PublishAsync(caller, id, new("publish", asset.Revision));
        var current = (await fixture.Reader.FindAssetAsync(caller.TenantId, id))!;
        var saved = await seed.SaveCaseAsync(caller, id, null,
            new("case", "Small", Fixture.Input("1"), "Success", Fixture.Expected("Automatic")));
        var run = await seed.TestAsync(caller, id, new("run", current.SourceHash, [new(saved.Id, saved.Revision)], current.Revision));
        if (method is "RestoreAsync" or "PurgeAsync" or "RecycleBinAsync")
        {
            await seed.RecycleAsync(caller, id, new("recycle", current.Revision));
            current = (await fixture.Reader.FindAssetAsync(caller.TenantId, id))!;
        }

        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var events = new List<string>();
        var resource = method is "ListAsync" or "RecycleBinAsync" or "SaveAsync" ? null : id;
        var policy = new RecordingPolicy(caller, resource, token, denyAt, events);
        var reader = Observe(fixture.Reader, events, "read");
        var writer = Observe(fixture.Writer, events, "write");
        var engine = new DecisionEngine();
        var services = new ServiceCollection();
        services.AddSingleton(reader);
        services.AddSingleton(writer);
        services.AddSingleton<IDecisionCompiler>(engine);
        services.AddSingleton<IDecisionEvaluator>(engine);
        services.AddSingleton<IDecisionAccessPolicy>(policy);
        services.AddDecisionsDesign();
        var alternative = Observe<IDecisionOperations>(
            new DecisionDesignService(reader, writer, engine, engine, policy, new()), events, "alternative");
        if (replacement)
            services.UseDecisionOperations(_ => alternative);
        services.ValidateDecisionsDesign();

        var descriptor = Assert.Single(services, item => item.ServiceType == typeof(OperationsFactory));
        var selection = Assert.IsType<OperationsFactory>(descriptor.ImplementationInstance);
        services.Replace(ServiceDescriptor.Singleton<OperationsFactory>((provider, selectedPolicy) =>
        {
            Assert.Same(policy, selectedPolicy);
            var selected = selection(provider, selectedPolicy);
            if (replacement)
                Assert.Same(alternative, selected);
            else
                Assert.IsType<DecisionDesignService>(selected);
            return Observe(selected, events, "selected");
        }));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IDecisionAdministration>();
        Assert.Null(scope.ServiceProvider.GetService<IDecisionOperations>());
        Assert.Null(scope.ServiceProvider.GetService<DecisionDesignService>());

        const string operation = "target";
        var life = new DecisionLifecycleRequest(operation, current.Revision);
        Task Invoke() => method switch
        {
            "ListAsync" => service.ListAsync(caller, token),
            "RecycleBinAsync" => service.RecycleBinAsync(caller, token),
            "GetAsync" => service.GetAsync(caller, id, token),
            "SaveAsync" => service.SaveAsync(caller, null, new(operation, "New", Fixture.Xml), token),
            "ValidateAsync" => service.ValidateAsync(caller, id, new(current.Revision), token),
            "PublishAsync" => service.PublishAsync(caller, id, new(operation, current.Revision), token),
            "UnpublishAsync" => service.UnpublishAsync(caller, id, life, token),
            "RecycleAsync" => service.RecycleAsync(caller, id, life, token),
            "RestoreAsync" => service.RestoreAsync(caller, id, life, token),
            "PurgeAsync" => service.PurgeAsync(caller, id, life, token),
            "VersionsAsync" => service.VersionsAsync(caller, id, token),
            "GetVersionAsync" => service.GetVersionAsync(caller, new(id, version.Id), token),
            "CloneAsync" => service.CloneAsync(caller, id, new(operation, current.Revision, version.Id), token),
            "EvaluateAsync" => service.EvaluateAsync(caller, id, new(version.Id, Fixture.Input("1")), token),
            "ExportAsync" => service.ExportAsync(caller, id, version.Id, token),
            "CasesAsync" => service.CasesAsync(caller, id, token),
            "SaveCaseAsync" => service.SaveCaseAsync(caller, id, null, new(operation, "Large", Fixture.Input("1500"), "Success", Fixture.Expected("Manager")), token),
            "DeleteCaseAsync" => service.DeleteCaseAsync(caller, id, saved.Id, operation, saved.Revision, token),
            "TestAsync" => service.TestAsync(caller, id, new(operation, current.SourceHash, [new(saved.Id, saved.Revision)], current.Revision), token),
            "RunsAsync" => service.RunsAsync(caller, id, token),
            "GetRunAsync" => service.GetRunAsync(caller, new(id, run.Id), token),
            "DeleteRunAsync" => service.DeleteRunAsync(caller, new(id, run.Id), operation, token),
            _ => throw new InvalidOperationException(method)
        };

        if (granted)
            await Invoke();
        else
            await Assert.ThrowsAsync<PermissionDeniedException>(Invoke);

        Assert.NotEmpty(events);
        Assert.StartsWith("policy/", events[0]);
        var mutations = events.Count(item => item.StartsWith("write/"));
        var selected = events.Where(item => item.StartsWith("selected/")).ToArray();
        if (granted)
            Assert.Equal("selected/" + method, Assert.Single(selected));
        else
            Assert.Empty(selected);
        var alternateCalls = events.Where(item => item.StartsWith("alternative/")).ToArray();
        if (replacement && granted)
            Assert.Equal("alternative/" + method, Assert.Single(alternateCalls));
        else
            Assert.Empty(alternateCalls);

        // A single entry decision may require several permissions. Later disclosure checks have a different purpose.
        var required = RequiredFor(method);
        var entry = events.TakeWhile(item => item.StartsWith("policy/")).Select(item => item["policy/".Length..]).ToArray();
        Assert.Equal(granted ? required : required[..denyAt], entry);
        var authorizations = entry.Count(permission => permission == required[0]);

        var changesState = method is "SaveAsync" or "PublishAsync" or "UnpublishAsync" or "RecycleAsync" or "RestoreAsync"
            or "PurgeAsync" or "CloneAsync" or "SaveCaseAsync" or "DeleteCaseAsync" or "TestAsync" or "DeleteRunAsync";
        Assert.Equal(granted && changesState ? 1 : 0, mutations);
        var receipt = await fixture.Reader.FindOperationAsync(new(caller.TenantId, caller.SubjectId, operation));
        Assert.Equal(granted && changesState, receipt != null);
        if (!granted)
        {
            Assert.Equal(denyAt, events.Count);
            Assert.Equal(current.Revision, (await fixture.Reader.FindAssetAsync(caller.TenantId, id))!.Revision);
            Assert.NotNull(await fixture.Reader.FindCaseAsync(caller.TenantId, id, saved.Id));
            Assert.NotNull(await fixture.Reader.FindRunAsync(caller.TenantId, id, run.Id));
        }
        else
            Assert.Contains(events, item => item.StartsWith("read/") || item.StartsWith("write/"));

        // The inventory accepts one primary denial per method and registration.
        if (denyAt > 1)
            return;

        output.WriteLine("Elsa.ProtectedOperation " + JsonSerializer.Serialize(new
        {
            head = Revision, scope = "production", project = Project, contract = typeof(IDecisionAdministration).FullName, operation = method,
            registration = replacement ? "replacement" : "default", outcome = granted ? "granted" : "denied",
            authorizations, invocations = selected.Length, mutations
        }));
    }

    private static string[] RequiredFor(string method) => method switch
    {
        "ListAsync" or "RecycleBinAsync" or "GetAsync" or "VersionsAsync" or "GetVersionAsync" => ["decisions:read"],
        "SaveAsync" or "ValidateAsync" or "RecycleAsync" or "RestoreAsync" or "PurgeAsync" => ["decisions:manage"],
        "CasesAsync" or "TestAsync" => ["decisions:test", "decisions:read"],
        "CloneAsync" => ["decisions:manage", "decisions:read", "decisions:source"],
        "DeleteCaseAsync" or "SaveCaseAsync" => ["decisions:test", "decisions:manage"],
        "DeleteRunAsync" => ["decisions:history", "decisions:manage"],
        "EvaluateAsync" => ["decisions:evaluate"],
        "ExportAsync" => ["decisions:read", "decisions:source"],
        "GetRunAsync" or "RunsAsync" => ["decisions:history", "decisions:read"],
        "PublishAsync" => ["decisions:publish", "decisions:read"],
        "UnpublishAsync" => ["decisions:publish"],
        _ => throw new ArgumentOutOfRangeException(nameof(method))
    };

    private static T Observe<T>(T target, List<string> events, string kind) where T : class
    {
        var wrapper = DispatchProxy.Create<T, RecordingProxy>();
        var observer = (RecordingProxy)(object)wrapper;
        observer.Target = target;
        observer.Events = events;
        observer.Kind = kind;
        return wrapper;
    }

    public class RecordingProxy : DispatchProxy
    {
        public object Target { get; set; } = null!;
        public List<string> Events { get; set; } = null!;
        public string Kind { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            Events.Add(Kind + "/" + method!.Name);
            return method.Invoke(Target, args);
        }
    }

    private sealed class RecordingPolicy(DecisionCaller expected, string? expectedResource, CancellationToken token, int denyAt, List<string> events) : IDecisionAccessPolicy
    {
        private int _calls;

        public ValueTask<bool> IsAllowedAsync(DecisionCaller caller, string permission, object? resource = null, CancellationToken cancellationToken = default)
        {
            Assert.Equal(expected, caller);
            Assert.Equal(token, cancellationToken);
            if (events.Count == _calls)
                Assert.Equal(expectedResource, resource);
            events.Add("policy/" + permission);
            return ValueTask.FromResult(++_calls != denyAt);
        }
    }
}
