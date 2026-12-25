namespace Elsa.Workflows.Runtime.Http.Contracts;

/// <summary>
/// Keeps the shell's HTTP route table equal to the durable routes. One run finishes before the next starts, because
/// reading the routes and replacing the table is not atomic: an older read could otherwise replace a newer table.
/// </summary>
public interface IHttpEndpointRouteTableSynchronizer
{
    /// <summary>
    /// Replaces the table when the durable routes differ from it, whichever node changed them, and returns whether it did.
    /// </summary>
    ValueTask<bool> ConvergeAsync(CancellationToken cancellationToken = default);
}
