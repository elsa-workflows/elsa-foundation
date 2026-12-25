namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal sealed record SqliteWorkflowHistoryRow(string Reference, InstanceStatus Status, string Header, long UpdatedAt);
}
