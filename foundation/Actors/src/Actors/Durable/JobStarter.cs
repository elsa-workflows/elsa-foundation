using Elsa.Actors.Jobs;

namespace Elsa.Actors.Durable;

/// <summary>Lets a commit give the jobs that it creates to the host that commits, so that no worker has to look for them.</summary>
/// <param name="Reserve">
/// Keeps a slot of the host for each job of the turn that it can run after the turn's commit. Each one ends in <paramref name="Start"/> or
/// <paramref name="Withdraw"/>.
/// </param>
/// <param name="Start">Runs the job if the commit gave it to this host. Otherwise it waits for a worker, like every other job.</param>
/// <param name="Withdraw">Gives the slot back, because the job was not created.</param>
internal sealed record JobStarter(Func<TurnOutcome, IReadOnlyList<JobStart>> Reserve, Action<JobStart> Start, Action<JobStart> Withdraw);
