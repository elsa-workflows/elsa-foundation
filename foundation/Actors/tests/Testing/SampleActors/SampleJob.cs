using Elsa.Actors.Addressing;
using Elsa.Actors.Durable;

namespace Elsa.Actors.SampleActors;

/// <summary>The attempt observed by a sample execution model.</summary>
public sealed class SampleJob
{
    private readonly IJob _job;
    internal SampleJob(IJob job) => _job = job;

    public InstanceRef Instance => _job.Instance;
    public long Creation => _job.Creation;
    public string? AttemptId => _job.AttemptId;
    public int AttemptNumber => _job.AttemptNumber;
    public int FailedAttempts => _job.FailedAttempts;
    public long? Deadline => _job.Deadline;
    public string Key => _job.Key;
    public string? Arguments => _job.Arguments;
}
