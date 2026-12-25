using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;

namespace Kernel.EntityFramework;

/// <summary>
/// Settles the messages that a workflow receives after it ended, in the open transaction of its <see cref="KernelDb"/>. The workflow itself runs no
/// turn for them, but it still ends its children one page at a time, and forgets the ones that report that they ended.
/// </summary>
internal static class EndedWorkflowWriter
{
    /// <summary>False when the workflow or its messages are no longer what the owner read. The caller then rolls back.</summary>
    internal static async Task<bool> TrySaveAsync(KernelDb db, TerminalRootInputs inputs, CancellationToken token)
    {
        var root = inputs.Root;
        await using var engine = EngineDialect.For(db).Open(db);
        if (await HeldWorkflow.HoldAsync(db, engine, root, token) is not { } workflow ||
            workflow.Row is not { TerminalAt: not null, ParkAt: null } row || row.TerminalRevision != row.Revision) return false;
        var inbox = new WorkflowInbox(db, engine, row);
        if (inputs.SettledJobs.Length > 0 && await inbox.Messages.AnyAsync(message =>
                message.InboxScope == RootTimedJobScope && inputs.SettledJobs.Contains(message.Id) && !message.Done, token)) return false;
        if (await inbox.SettleDueAsync(root.Reference, inputs.Keys, inputs.HeldOperator is null ? null : [inputs.HeldOperator], inputs.Issue,
                commandsOnly: false, token) is not { } messages) return false;
        ForgetEndedChildren(row, messages);
        return await workflow.TrySaveAsync(token) &&
            await DrainRootChildCascadeAsync(db, root, inputs.Keys, inputs.ChildReference, inputs.ChildHandle, row.TerminalRevision!.Value, token);
    }

    private static void ForgetEndedChildren(StoredActor row, Message[] messages)
    {
        if (row.Children is null) return;
        var children = ChildRegistry.Read(row.Children);
        var ended = messages.Where(message => message.FoundationRootChildNotice && message.Read<FoundationChildNotice>().Final)
            .Count(message => children.Remove(new(message.Sender!, message.SenderCreation)));
        if (ended > 0) row.Children = ChildRegistry.Write(children);
    }
}
