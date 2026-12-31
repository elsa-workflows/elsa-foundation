using Elsa.Actors.Jobs;

namespace Elsa.Actors.Durable;

/// <summary>Lets a commit give the jobs that it creates to the host that commits, so that no worker has to look for them.</summary>
internal interface IJobStarter
{
    /// <summary>
    /// Keeps a slot of the host for each job of the turn that it can run after the turn's commit. Each one ends in <see cref="Start"/> or
    /// <see cref="Withdraw"/>.
    /// </summary>
    IReadOnlyList<JobStart> Reserve(TurnOutcome turn);

    /// <summary>Runs the job if the commit gave it to this host. Otherwise it waits for a worker, like every other job.</summary>
    void Start(JobStart start);

    /// <summary>Gives the slot back, because the job was not created.</summary>
    void Withdraw(JobStart start);
}
