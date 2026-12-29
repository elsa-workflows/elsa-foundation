namespace Elsa.Modularity.Core.Contracts;

/// <summary>Reads recorded failures for the shells that have not recovered.</summary>
public interface IShellActivationDiagnostics
{
    ShellActivationSnapshot Read();
}

/// <summary>A timestamped view of the recorded activation failures.</summary>
public sealed record ShellActivationSnapshot(DateTimeOffset ObservedAt, IReadOnlyList<ShellActivationDiagnostic> Failures);

/// <summary>Safe metadata for a failed activation. Exception messages remain in the host log.</summary>
public sealed record ShellActivationDiagnostic(
    string Shell, int Attempts, string FailureType, DateTimeOffset FirstFailedAt, DateTimeOffset NextAttemptAt,
    string? RefusingModule, string? RefusalCode, IReadOnlyList<string> PendingMigrations);
