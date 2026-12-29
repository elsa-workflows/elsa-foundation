namespace Elsa.Persistence.EntityFrameworkCore.Tooling;

/// <summary>The independent, streamed inspection capability for explicit private environment inputs.</summary>
/// <remarks>Candidate-v1 remains file-only; this version does not widen its request or response.</remarks>
internal static class EfCandidateEnvironmentInspectionContract
{
    /// <summary>The closed environment-inspection request and response envelope version.</summary>
    public const int Version = 1;
}
