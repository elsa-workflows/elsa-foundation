using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    internal sealed record RootCascadeJobs(JobRegistration[] Entries);
    internal sealed record RootCascadeJobPage(WorkerRoot Parent, JobRegistration[] Jobs);
    internal sealed record RootChildCascade(WorkerRoot Parent, long Revision, int Cursor, CreationAddress[] Children,
        RootCascadeJobs? Jobs = null);

    /// <summary>
    /// What the end of a workflow tells its children and does to its jobs with this commit. When there is more than a page of them, a message to the
    /// workflow itself goes on with the next page.
    /// </summary>
    private static RootChildEffects WithCascade(WorkerRoot root, InstanceRow next, CascadeRegistry registry, RootChildEffects? effects)
    {
        if (effects is null) throw new RootShapeRefusal();
        var page = CascadeProtocol.Page(next, registry, 0, next.Revision);
        return effects with
        {
            JobPage = page.Jobs.Count == 0 ? null : new(root, [.. page.Jobs]),
            Cascade = page.Next is not { } pending ? null :
                new(root, next.Revision, pending.Cursor, [.. registry.Children], registry.Jobs.IsEmpty ? null : new([.. registry.Jobs]))
        };
    }
}
