using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

public static class ChildCascadeChecks
{
    public static int Registered(string? registry) => ChildRegistry.Read(registry).Count;

    /// <summary>
    /// A cancelling turn's cascade names, in order, the stored registry without the children whose final notice the turn consumes.
    /// The owner checks that before it hands the turn to the store.
    /// </summary>
    public static void CheckDispatch()
    {
        const string parent = "parent-actor";
        CreationAddress a = new("child-a", 1), b = new("child-b", 1), stranger = new("child-c", 1);
        var stored = ChildRegistry.Write([a, b]);
        var previous = new InstanceRow(parent, "model", "definition", InstanceStatus.Running, "{}", 1, null, Children: stored, Creation: 1);
        var next = previous with { Status = InstanceStatus.Cancelled, Revision = 2, Children = null };

        Message Notice(CreationAddress child, bool final = true, string target = parent, long targetCreation = 1) =>
            FoundationChildNotice.Create(new InstanceRow(child.Id, "model", "definition", final ? InstanceStatus.Finished : InstanceStatus.Faulted,
                "{}", 3, target, Creation: child.Creation, ParentCreation: targetCreation), null, final);
        CascadeCommit? Cascade(params CreationAddress[] children) => children.Length == 0 ? null : new(new CascadeRegistry([], [.. children]));

        bool Dispatches(string? registry, Message[] consumed, CreationAddress[] cascade, bool durable = true) =>
            ActorAdapter.CascadesResidualChildren(new TurnOutcome(parent)
            {
                Row = next, Consumed = [.. consumed.Select(message => new Delivery(message, 1) { Durable = durable })],
                FoundationCascade = Cascade(cascade)
            }, previous with { Children = registry }, next);
        Require(Dispatches(stored, [Notice(b)], [a]), "dispatch accepts a cascade over the child whose sibling's final notice the turn consumes");
        Require(Dispatches(ChildRegistry.Write([b]), [Notice(b)], []), "dispatch accepts no child cascade when the turn consumes the only child's final notice");
        Require(Dispatches(stored, [], [a, b]), "dispatch accepts the whole registry when the turn consumes no notice");
        Require(!Dispatches(stored, [], [a]), "dispatch refuses a cascade that omits a child whose notice the turn did not consume");
        Require(!Dispatches(stored, [Notice(b, final: false)], [a]), "dispatch refuses a cascade that omits a child on a non-final notice");
        Require(!Dispatches(stored, [Notice(b)], [a], durable: false), "dispatch refuses a cascade that omits a child on a notice that is no row");
        Require(!Dispatches(stored, [Notice(b, target: "another-parent")], [a]) && !Dispatches(stored, [Notice(b, targetCreation: 2)], [a]),
            "dispatch refuses a cascade that omits a child on a notice for another parent or creation");
        Require(!Dispatches(stored, [Notice(b)], [a, stranger]) && !Dispatches(stored, [Notice(b)], [stranger]),
            "dispatch refuses a cascade naming a child the stored registry does not hold");
        Require(!Dispatches(stored, [Notice(b)], []) && !Dispatches(stored, [], [b, a]),
            "dispatch refuses a cascade that drops a remaining child or reorders the registry");

        static void Require(bool passed, string description)
        {
            if (!passed) throw new InvalidOperationException("Failed: " + description);
            Console.WriteLine("ok " + description);
        }
    }
}
