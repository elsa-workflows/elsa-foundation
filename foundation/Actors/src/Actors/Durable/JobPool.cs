namespace Elsa.Actors.Durable;

/// <summary>The name of a worker pool is up to the host, apart from this one.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public static class JobPool
{
    /// <summary>The pool of every job and every host without a pool of its own.</summary>
    public const string Default = "default";

    /// <summary>Whether a name has 1 to 64 letters, digits, dashes and underscores. The engine compares names exactly, so a host passes all of them in lower case.</summary>
    public static bool IsName(string name) => name.Length is > 0 and <= 64 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}

/// <summary>A job that another scheduler may start.</summary>
/// <param name="Reference">Starts the job once, on any host of its pool. A repeated reference does nothing.</param>
/// <param name="Name">The name of the job's handler.</param>
/// <param name="Pool">The worker pool of the job. Only a host in this pool can start it.</param>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record JobOffer(string Reference, string Name, string Pool);

/// <summary>The jobs of one worker pool, over all hosts.</summary>
/// <param name="IsFull">Whether the host should start fewer of these jobs.</param>
/// <param name="IsStuck">Whether a pool that this host is not in had jobs to start for a while, and ran none.</param>
/// <param name="Waiting">How many jobs wait for a worker. For a pool that this host is not in, only those that a free worker could start.</param>
/// <param name="Running">How many jobs run.</param>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public readonly record struct JobQueueState(string Pool, bool IsFull, bool IsStuck, int Waiting, int Running);
