namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>What a tenant's run looks like in the store of a host.</summary>
internal static class RootState
{
    /// <summary>Every checkpoint state starts with this, and a read refuses a state that does not.</summary>
    internal const string Prefix = StoredState.Family + "13:public-root-composed:timed-jobs+stable-body+replies:";

    internal static bool Ends(InstanceStatus status) =>
        status is InstanceStatus.Finished or InstanceStatus.Cancelled or InstanceStatus.Faulted;
}
