namespace Elsa.Endurance;

/// <summary>What a run does. Every property is an option on the command line, such as <c>--duration 01:00:00</c>.</summary>
internal sealed record EnduranceSettings
{
    public const string AllFaults = "all";
    public const string NoFaults = "none";

    /// <summary>The Essentials image to test, such as <c>elsaworkflows/elsa-essentials-host:4.0.0</c>.</summary>
    public required string Image { get; init; }

    /// <summary>
    /// A newer image, for a rolling upgrade under load. Around the middle of the run the hosts get it one by one, ten minutes apart, so
    /// that faults also hit a cluster of both releases.
    /// </summary>
    public string? UpgradeTo { get; init; }

    /// <summary>The folder for the report, the measurements and the logs of the hosts. It must be new or empty.</summary>
    public string Output { get; init; } = "endurance-output";

    /// <summary>How long the load and the faults last. The run itself takes a few minutes more, to let the last orders finish.</summary>
    public TimeSpan Duration { get; init; } = TimeSpan.FromMinutes(10);

    public int Hosts { get; init; } = 3;

    /// <summary>How many orders are started each second, over all scenarios.</summary>
    public double Rate { get; init; } = 2;

    /// <summary><c>all</c>, <c>none</c>, or the one to repeat as the event log names it, such as <c>postgres hangs</c>.</summary>
    public string Faults { get; init; } = AllFaults;

    /// <summary>Decides which faults happen, when and to which host.</summary>
    public int Seed { get; init; } = Random.Shared.Next();

    /// <summary>
    /// Whether the engine shares one database with the rest of Elsa. The engine then takes another path to start a run, so both
    /// layouts need a test.
    /// </summary>
    public bool SharedDatabase { get; init; }

    /// <summary>How long Elsa keeps finished runs. Table sizes can only stay flat in a run that lasts longer than this.</summary>
    public TimeSpan Retention { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>
    /// An order that needs longer than this, besides its planned wait, took too long to recover from a fault. A complete order stays
    /// open for as long after its last effect, to catch one that comes too often.
    /// </summary>
    public TimeSpan SlowAfter { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>An order that is not complete after this time, besides its planned wait, is lost.</summary>
    public TimeSpan LostAfter { get; init; } = TimeSpan.FromMinutes(10);

    public string PostgresImage { get; init; } = "postgres:17-alpine";
}
