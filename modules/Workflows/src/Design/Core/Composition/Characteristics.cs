using System.Reflection;
using Elsa.Activities;
using Elsa.Activities.Composition;

namespace Elsa.Workflows.Design.Core.Composition;

/// <summary>Catalog identity without build metadata. Runtime compatibility alone cannot establish a design-time fact.</summary>
public sealed record ActivityVersionKey(string TypeKey, string Version)
{
    public static ActivityVersionKey For<TActivity>() where TActivity : class, IActivityImplementation =>
        new(ActivityAttribute.KeyOf(typeof(TActivity)), VersionAttribute.Of(typeof(TActivity)).Split('+')[0]);
}


/// <summary>Packages supply facts. The composing host assigns their provenance and authority.</summary>
public sealed class Declarations
{
    internal Dictionary<(ActivityVersionKey Activity, Type Definition), Func<Occurrence, Fact>> Rules { get; } = [];

    public Declarations FromAttributes<TActivity>(ActivityVersionKey activity)
    {
        foreach (var attribute in typeof(TActivity).GetCustomAttributes<CharacteristicDeclarationAttribute>(inherit: false))
            Add(activity, attribute);
        return this;
    }

    internal void Add(ActivityVersionKey activity, CharacteristicDeclarationAttribute attribute) =>
        Rules.Add((activity, attribute.Definition.GetType()), occurrence => attribute.Inspect(occurrence));

    public Declarations For<T>(ActivityVersionKey activity, bool value, string reason)
        where T : BooleanCharacteristic, new() =>
        For<T>(activity, _ => new Fact(value ? Answer.Yes : Answer.No, reason));

    public Declarations For<T>(ActivityVersionKey activity, Func<Occurrence, Fact> inspect)
        where T : BooleanCharacteristic, new()
    {
        ArgumentNullException.ThrowIfNull(inspect);
        Rules.Add((activity, typeof(T)), inspect);
        return this;
    }
}
