using System.Reflection;
using System.Runtime.CompilerServices;

namespace Elsa.Workflows.Engine.Partitions.Checks.Contracts;

// Inside the namespace, so that these win over the same names in the project's global usings.
using Elsa.Actors.Core;
using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Model.WorkflowActors;

internal static class ContractBoundaryCheck
{
    private static readonly string[] ImplementationWords =
        ["Partition", "Epoch", "Fence", "Lease", "Position", "NodeRecord", "EngineStore", "TenantColumn", "Sql", "SQL"];

    // Playback positions are actor-relative ranks.
    private static readonly HashSet<MemberInfo> DomainVocabularyMembers = new[]
    {
        typeof(ActorPlaybackQuery).GetProperty(nameof(ActorPlaybackQuery.Position))!,
        typeof(ActorPlaybackEntry).GetProperty(nameof(ActorPlaybackEntry.Position))!,
        typeof(ActorPlaybackPage).GetProperty(nameof(ActorPlaybackPage.SelectedPosition))!
    }.SelectMany(property => property.GetAccessors().Cast<MemberInfo>().Prepend(property)).ToHashSet();

    public static int Run()
    {
        var foundation = typeof(ActorRef).Assembly;
        var model = typeof(EffectKey).Assembly;
        var faults = new List<string>();
        Check(foundation, faults);
        Check(model, faults, foundation);
        Check(typeof(WorkflowActor).Assembly, faults, foundation, model);
        if (typeof(IIngress).Assembly != foundation || typeof(BoundScope).Assembly != foundation)
            faults.Add("Ingress and its trusted scope must live with actor identity");
        CheckScope(typeof(IIngress), faults);
        Type[] actorReads =
        [
            typeof(IActorReads), typeof(IActorParkInboxReads), typeof(IActorCommittedStateReads),
            typeof(IActorCommittedRetirementReads), typeof(IActorSequencedJournalReads), typeof(IActorLabelCounts),
            typeof(IActorRetentionPolicies)
        ];
        foreach (var contract in actorReads)
        {
            if (contract.Assembly != foundation)
                faults.Add($"{contract.Name} must live with actor identity");
            CheckScope(contract, faults);
        }
        if (typeof(IActorTerminalOutputReads).Assembly != model || typeof(ActorTerminalOutput).Assembly != model ||
            typeof(IActorPlaybackReads).Assembly != model || typeof(IActorRecordedValues).Assembly != model)
            faults.Add("Named terminal outputs, playback and recorded values must stay in the workflow engine");
        // Providers see inbox keys, placement, ownership and store failures. Actor types and execution models must compile without the built-in runtime.
        Type[] runtimeTypes =
        [
            typeof(InboxKey), typeof(Failure), typeof(StoreException), typeof(StoreFormatException),
            typeof(DurableKeyJson), typeof(IWakeSignal),
            typeof(InstanceRef), typeof(CreationAddress), typeof(IMembership), typeof(ClusterView), typeof(Lease),
            typeof(PartitionFence), typeof(OwnedLease), typeof(OwnedEpoch), typeof(NodeBeat), typeof(IActorOwnershipStore)
        ];
        foreach (var type in runtimeTypes)
            if (type.Assembly.GetName().Name != "Elsa.Actors")
                faults.Add($"{type.Name} must live in the built-in actor runtime");
        if (!typeof(IActorOwnershipStore).IsAssignableFrom(typeof(IWorkerStore)) ||
            !typeof(IMembership).IsAssignableFrom(typeof(IActorOwnershipStore)))
            faults.Add("The worker store must supply partition ownership and membership");
        CheckModelTenant(faults);
        if (typeof(IActorTurn).GetMethod(nameof(ITurn.RecordValue)) is not null ||
            typeof(ITurn).GetMethod(nameof(ITurn.RecordValue))?.IsAbstract != true)
            faults.Add("Recording a value must be required on workflow turns and absent from ordinary actor turns");
        if (typeof(BoundScope).GetConstructors().Length != 0 || typeof(BoundScope).GetProperty(nameof(BoundScope.Tenant))?.CanWrite != false ||
            typeof(BoundScope).GetProperty(nameof(BoundScope.IsHostIsolated))?.CanWrite != false)
            faults.Add("BoundScope must have no public constructor or writable tenant or isolation flag");
        if (foundation == model || typeof(IActorType).Assembly != foundation || typeof(IActorTurn).Assembly != foundation ||
            typeof(IActorContributionSink).Assembly != foundation || typeof(IActorContributions).Assembly != foundation ||
            typeof(IActorContributionMapper<>).Assembly != foundation || typeof(ActorContributionContext).Assembly != foundation ||
            typeof(IActorRowStager).Assembly != foundation || typeof(IActorJournalProjector).Assembly != foundation ||
            typeof(ActorJournalRow).Assembly != foundation)
            faults.Add("Actor turns and their optional contribution capability must live with actor identity, independently of workflow contracts");
        var issuers = typeof(BoundScope).Assembly.GetCustomAttributes<InternalsVisibleToAttribute>().Select(a => a.AssemblyName).ToHashSet(StringComparer.Ordinal);
        if (!issuers.SetEquals(["Elsa.Actors.Hosting", "Elsa.Actors.Testing"]))
            faults.Add("The set of assemblies authorized to construct BoundScope changed");
        BoundScopeChecks.Check(faults);
        foreach (var fault in faults)
            Console.Error.WriteLine(fault);
        if (faults.Count == 0)
            Console.WriteLine("ok the contract packages expose no implementation names or references");
        return faults.Count == 0 ? 0 : 1;
    }

    private static void CheckScope(Type contract, List<string> faults)
    {
        foreach (var method in contract.GetInterfaces().Prepend(contract).SelectMany(t => t.GetMethods()))
        {
            var parameters = method.GetParameters();
            if (parameters.Length == 0 || parameters[0].ParameterType != typeof(BoundScope)
                || parameters.Any(p => p.ParameterType == typeof(string) && string.Equals(p.Name, "tenant", StringComparison.OrdinalIgnoreCase)))
                faults.Add($"{contract.Name}.{method.Name} must use a bound scope as its only tenant source");
        }
    }

    private static void CheckModelTenant(List<string> faults)
    {
        if (typeof(ITurn).GetProperty(nameof(ITurn.Instance))?.CanWrite != false ||
            typeof(InstanceInfo).GetProperty(nameof(InstanceInfo.Tenant))?.CanWrite != false)
            faults.Add("A model must see the tenant through a read-only instance");

        foreach (var contract in new[] { typeof(IActorTurn), typeof(ITurn) })
        {
            foreach (var method in contract.GetMethods().Where(method => method.Name == nameof(ITurn.Send)))
            {
                var parameters = method.GetParameters();
                if (parameters is not [{ ParameterType: var target }, ..] || target != typeof(ActorRef) ||
                    parameters.Any(parameter => string.Equals(parameter.Name, "tenant", StringComparison.OrdinalIgnoreCase)))
                    faults.Add($"{contract.Name}.{method.Name} must address an exact ref without an explicit tenant");
            }
        }
    }

    private static void Check(Assembly assembly, List<string> faults, params Assembly[] allowedContracts)
    {
        var allowed = allowedContracts.Select(contract => contract.GetName().Name).ToHashSet(StringComparer.Ordinal);
        foreach (var reference in assembly.GetReferencedAssemblies())
            if (reference.Name is { } name && !allowed.Contains(name) && name is not ("System" or "netstandard") && !name.StartsWith("System.", StringComparison.Ordinal))
                faults.Add($"{assembly.GetName().Name} references {name}");

        foreach (var type in assembly.GetExportedTypes())
        {
            CheckName(type.Name, type.FullName!, faults);
            const BindingFlags publicMembers = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var member in type.GetMembers(publicMembers))
            {
                if (!DomainVocabularyMembers.Contains(member))
                    CheckName(member.Name, $"{type.FullName}.{member.Name}", faults);
                foreach (var signature in Signature(member))
                    CheckType(signature, $"{type.FullName}.{member.Name} signature", faults);
            }
        }
    }

    private static IEnumerable<Type> Signature(MemberInfo member) => member switch
    {
        MethodInfo method => method.GetParameters().Select(p => p.ParameterType).Append(method.ReturnType),
        ConstructorInfo constructor => constructor.GetParameters().Select(p => p.ParameterType),
        PropertyInfo property => [property.PropertyType],
        FieldInfo field => [field.FieldType],
        EventInfo { EventHandlerType: { } handler } => [handler],
        _ => [],
    };

    private static void CheckType(Type type, string location, List<string> faults)
    {
        CheckName(type.Name, location, faults);
        if (type.GetElementType() is { } element) CheckType(element, location, faults);
        foreach (var argument in type.GenericTypeArguments) CheckType(argument, location, faults);
    }

    private static void CheckName(string name, string location, List<string> faults)
    {
        if (name == "Q" || ImplementationWords.Any(word => name.Contains(word, StringComparison.Ordinal)))
            faults.Add($"{location} exposes implementation vocabulary ({name})");
    }
}
