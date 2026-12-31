namespace Elsa.Endurance;

/// <summary>What a run proved. The value is the exit code.</summary>
internal enum Verdict
{
    /// <summary>Elsa kept every promise.</summary>
    Passed = 0,

    /// <summary>Elsa broke a promise.</summary>
    Failed = 1,

    /// <summary>The run could not start, was ended, or the test itself failed.</summary>
    NotJudged = 2
}
