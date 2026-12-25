namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>A background job that another scheduler may start.</summary>
/// <param name="Reference">Starts the job once, on any host. It names the job, and holds nothing of its arguments.</param>
/// <param name="JobName">The name under which a module registered the job, or the type of a background activity.</param>
public sealed record JobDelivery(string Reference, string JobName);
