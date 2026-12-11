using System.Reflection;

namespace Elsa.Docs.Reference;

/// <summary>What the default host refuses of one activity: the whole activity, or some of its inputs.</summary>
internal sealed record HostStatus(bool Refused, IReadOnlySet<string> RefusedInputs);

/// <summary>
/// The default host runs workflows on the workflow kernel. This reads the kernel host's own tables, so the reference
/// says what the host does without restating why:
/// <list type="bullet">
/// <item>An activity whose key is in <c>Kernel.Native.NativeActivityCatalog</c> runs natively. Each of its inputs is
/// mapped by <c>NativeActivityShape</c>: an input it has no rule and no Native input for, or one whose rule is
/// "unmodelled" with a reason, is refused (an unmodelled rule without a reason is accepted and dropped).</item>
/// <item>Any other CLR activity is an installed activity. <c>InstalledActivities.Refusal(Type)</c> says whether the host
/// runs it at all (it refuses one that waits, holds child activities, or has a credential or connection input).</item>
/// <item>A built-in engine step runs when its key is in <c>NativeActivityCatalog.Intrinsics</c>.</item>
/// </list>
/// The shape table and the installed-activity check are internal to the kernel host, so they are read by reflection.
/// When they move or change shape the generator fails and names what it could not find.
/// </summary>
internal sealed class KernelRules
{
    private const string KernelAssembly = "Elsa.Workflows.Runtime.KernelHost";
    private const string ShapeTypeName = "Elsa.Workflows.Runtime.KernelHost.NativeActivityShape";
    private const string InstalledTypeName = "Elsa.Workflows.Runtime.KernelHost.InstalledActivities";
    private const string UnmodelledTypeName = "Elsa.Workflows.Runtime.KernelHost.InputRule+Unmodelled";

    private readonly MethodInfo _shapeFor;
    private readonly MethodInfo _ruleFor;
    private readonly MethodInfo _installedRefusal;
    private readonly Type _unmodelled;
    private readonly PropertyInfo _unmodelledReason;

    private KernelRules(MethodInfo shapeFor, MethodInfo ruleFor, MethodInfo installedRefusal, Type unmodelled, PropertyInfo unmodelledReason)
    {
        _shapeFor = shapeFor;
        _ruleFor = ruleFor;
        _installedRefusal = installedRefusal;
        _unmodelled = unmodelled;
        _unmodelledReason = unmodelledReason;
    }

    public static KernelRules Load()
    {
        var assembly = typeof(Elsa.Workflows.Runtime.KernelHost.KernelHostCapabilities).Assembly;
        if (assembly.GetName().Name != KernelAssembly)
            throw Missing($"the assembly {KernelAssembly} (KernelHostCapabilities is now in {assembly.GetName().Name})");

        const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic;
        var shape = assembly.GetType(ShapeTypeName) ?? throw Missing(ShapeTypeName);
        var shapeFor = shape.GetMethod("For", any | BindingFlags.Static, [typeof(Type)]) ?? throw Missing($"{ShapeTypeName}.For(Type)");
        var ruleFor = shape.GetMethod("RuleFor", any | BindingFlags.Instance, [typeof(string)]) ?? throw Missing($"{ShapeTypeName}.RuleFor(string)");
        var installed = assembly.GetType(InstalledTypeName) ?? throw Missing(InstalledTypeName);
        var refusal = installed.GetMethod("Refusal", any | BindingFlags.Static, [typeof(Type)]) ?? throw Missing($"{InstalledTypeName}.Refusal(Type)");
        var unmodelled = assembly.GetType(UnmodelledTypeName) ?? throw Missing(UnmodelledTypeName);
        var reason = unmodelled.GetProperty("Reason") ?? throw Missing($"{UnmodelledTypeName}.Reason");
        return new KernelRules(shapeFor, ruleFor, refusal, unmodelled, reason);
    }

    public bool RunsBuiltIn(string key) => Kernel.Native.NativeActivityCatalog.Intrinsics.ContainsKey(key);

    public HostStatus Assess(string key, Type type, IEnumerable<string> inputKeys)
    {
        if (Kernel.Native.NativeActivityCatalog.Supported.TryGetValue(key, out var native))
        {
            var shape = Invoke(_shapeFor, null, native);
            var refused = new HashSet<string>(StringComparer.Ordinal);
            foreach (var input in inputKeys)
            {
                var rule = Invoke(_ruleFor, shape, input);
                if (rule is null || _unmodelled.IsInstanceOfType(rule) && !string.IsNullOrEmpty((string?)_unmodelledReason.GetValue(rule)))
                    refused.Add(input);
            }

            return new HostStatus(false, refused);
        }

        var whole = Invoke(_installedRefusal, null, type) is string;
        return new HostStatus(whole, new HashSet<string>(StringComparer.Ordinal));
    }

    private static object? Invoke(MethodInfo method, object? target, object argument)
    {
        try { return method.Invoke(target, [argument]); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            throw new GeneratorException($"{method.DeclaringType?.Name}.{method.Name}({argument}) failed: {error.InnerException.Message}");
        }
    }

    private static GeneratorException Missing(string what) => new(
        $"The reference generator reads the kernel host's rules by reflection and could not find {what}. " +
        "Update tools/docs/reference/Elsa.Docs.Reference/KernelRules.cs to read the rules where they now live.");
}
