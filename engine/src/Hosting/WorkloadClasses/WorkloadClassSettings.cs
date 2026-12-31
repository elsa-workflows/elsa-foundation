namespace Elsa.Workflows.Engine.Hosting.WorkloadClasses;

/// <summary>A kind of work that gets its own part of the engine, so that other workflows don't wait behind it.</summary>
public sealed class WorkloadClassSettings
{
    /// <summary>
    /// 1 to 4, and different for each class. It decides where the database keeps the work of the class, so every host needs the same number,
    /// and a class keeps it when others are added or removed.
    /// </summary>
    public int Number { get; set; } = 1;

    /// <summary>How many engine workers of this host only serve this class, 0 to 4, beside those for ordinary work.</summary>
    public int Workers { get; set; } = 1;

    /// <summary>The ids of the workflow definitions in this class.</summary>
    public string[]? Workflows { get; set; }

    /// <summary>
    /// The activity types of the triggers whose starts are in this class, such as <c>Elsa.Cron</c>. Only triggers in the workflow itself
    /// count, not standalone ones. A workflow that a class names under <see cref="Workflows"/> is in that class whatever starts it.
    /// </summary>
    public string[]? Sources { get; set; }

    /// <summary>
    /// The worker pool for the background jobs of this class. A job that has a <see cref="JobSettings.Pool"/> of its own keeps that one.
    /// Unset is the default pool. Every host needs the same value.
    /// </summary>
    public string? JobPool { get; set; }
}
