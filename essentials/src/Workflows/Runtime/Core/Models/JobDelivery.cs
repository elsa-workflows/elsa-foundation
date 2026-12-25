namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>A background job that another scheduler may start.</summary>
/// <param name="Reference">Starts the job once, on any host of its pool. It names the job, and holds nothing of its arguments.</param>
/// <param name="JobName">The name under which a module registered the job, or the type of a background activity.</param>
/// <param name="Pool">The worker pool of the job. Only a host in this pool can start it.</param>
public sealed record JobDelivery(string Reference, string JobName, string Pool);
