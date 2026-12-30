namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Inspect the selection issued by a real actor read, including the revision and time it seals.</summary>
public static class ParkedOperatorSelections
{
    public static string SealRunning(FoundationReadCursor cursor, string tenant, string reference) =>
        RootSelection.SealRunning(cursor, tenant, reference);

    public static bool MatchesRunning(FoundationReadCursor cursor, string? selection, string tenant, string reference) =>
        RootSelection.MatchesRunning(cursor, selection, tenant, reference);

    public static string SealPark(FoundationReadCursor cursor, string tenant, string reference, long revision, long at) =>
        RootSelection.SealPark(cursor, tenant, reference, revision, at);

    public static ParkStamp? OpenPark(FoundationReadCursor cursor, string? selection, string tenant, string reference) =>
        RootSelection.OpenPark(cursor, selection, tenant, reference) is { } mark ? new(mark.Revision, mark.At) : null;

    public static string SealTerminal(FoundationReadCursor cursor, string tenant, string reference, long revision, long at) =>
        RootSelection.SealTerminal(cursor, tenant, reference, revision, at);

    public static (long Revision, long At)? OpenTerminal(FoundationReadCursor cursor, string? selection, string tenant, string reference) =>
        RootSelection.OpenTerminal(cursor, selection, tenant, reference) is { } mark ? (mark.Revision, mark.At) : null;
}
