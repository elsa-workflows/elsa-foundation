using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>Occurrence membership begins with an actor's durable birth and settles with its retirement.</summary>
internal static class RootScheduleLineage
{
    internal static async Task<bool> BindChildrenAsync(KernelDb db, string tenant, string parentReference,
        string[] childReferences, CancellationToken token)
    {
        // Root children share their parent's partition even when detached. The owner fence covers the parent
        // checkpoint, the queued creators, and every child added to the cohort.
        var parent = await ReadMemberAsync(db, tenant, parentReference, token);
        if (parent is null) return true;
        if (parent.Retired) return false;

        return await RootScheduleStatements.For(db).InsertLineageChildrenAsync(db, tenant, parent.RootReference, childReferences, token) ==
            childReferences.Length;
    }

    private static async Task<RootScheduleStatements.LineageMember?> ReadMemberAsync(KernelDb db, string tenant, string reference,
        CancellationToken token)
    {
        var member = await RootScheduleStatements.For(db).ReadLineageMemberAsync(db, reference, token);
        if (member is not null && member.Tenant != tenant)
            throw new StoreFormatException("The schedule lineage does not match its actor.");
        return member;
    }
}
