namespace Elsa.Workflows.Engine.Durable;

/// <summary>Bounds shared by the worker, the stores and the validation of a recovery batch.</summary>
internal static class ParkLimits
{
    internal const int PageRows = 170;
    internal const int MaxRetryHandles = 500;
    internal const int MaxRestoreWaits = 4096;
    internal const int MaxRestoreBytes = 24 * 1024 * 1024;
    internal const int RestoreWaitAllowance = 5406;
}
