using Elsa.Endurance.Cluster;
using Elsa.Endurance.Orders;

namespace Elsa.Endurance.Scenarios;

/// <summary>
/// A kind of work that real applications give to Elsa: the workflow, how the outside world starts and drives it, and the effects
/// that each order must have.
/// </summary>
internal abstract class Scenario
{
    public abstract string Name { get; }

    /// <summary>How often this scenario is started, compared with the others.</summary>
    public virtual double Share => 1;

    /// <summary>Whether Elsa starts the runs by itself, so the load never does.</summary>
    public virtual bool StartsItself => false;

    /// <summary>The waits that the workflow itself plans. An order can't be called stuck before they are over.</summary>
    public virtual TimeSpan PlannedWait => TimeSpan.Zero;

    /// <summary>Whether Elsa may refuse a start, because another run excludes it.</summary>
    public virtual bool MayBeRefused => false;

    public abstract Task PublishAsync(ElsaClient elsa, Uri effects, CancellationToken cancellationToken);

    /// <summary>Gives one order to the cluster, and sets <see cref="Order.Start"/> once the answer is known.</summary>
    public abstract Task DriveAsync(Order order, ElsaClient elsa, CancellationToken cancellationToken);

    /// <summary>The steps that a complete order has: these and no others, each exactly once.</summary>
    public abstract IReadOnlyCollection<string> Steps(Order order);

    /// <summary>What is wrong with a complete order, besides the rules that hold for every scenario.</summary>
    public virtual IEnumerable<string> Check(Order order) => [];

    /// <summary>What is wrong with the scenario as a whole, judged by its open orders, or null.</summary>
    public virtual string? CheckProgress(IReadOnlyCollection<Order> open, DateTimeOffset now) => null;

    /// <summary>Whether the outside world accepts this step, or answers that it is unavailable.</summary>
    public virtual bool Accepts(Order order, string step) => true;

    /// <summary>Checks that a step sent what the workflow knew at that moment.</summary>
    protected static IEnumerable<string> Expect(Order order, string step, params object?[] content)
    {
        var expected = string.Join(',', content);
        var actual = order[step]!.Content;
        if (actual != expected) yield return $"Step '{step}' sent '{actual}' instead of '{expected}'.";
    }
}
