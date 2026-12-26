using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Jobs;

/// <summary>
/// What the driver of a job in the worker's process hands back to the worker's pass: the job's result, or that the
/// job never began (<see cref="Result"/> is null) or that the scheduler refused it.
/// </summary>
internal sealed record JobPublication(Delivery Ticket, Slot Slot, CancellationToken Attempt, Message? Result, long At, long Order, bool SchedulerRejected = false);
