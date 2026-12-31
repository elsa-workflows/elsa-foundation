namespace Elsa.Workflows.Engine.Model;

/// <summary>A background job that is not started again, because too many of its attempts ended without a result.</summary>
internal static class LostJob
{
    internal const string FaultCode = "job.lost";
    internal const string Error = "Too many attempts of this background job were lost, because their host died or stopped, so it was not started again. " +
        "The job may be what ends its host. Its effect outside the workflow may have happened.";
}
