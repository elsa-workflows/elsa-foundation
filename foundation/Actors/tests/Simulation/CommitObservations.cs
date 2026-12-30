namespace Elsa.Actors.Simulation;

/// <summary>Reads the same internal registries and control fields as the simulated worker.</summary>
public static class CommitObservations
{
    public static IReadOnlyList<CreationAddress> Children(string? keys) => ChildRegistry.Read(keys);
    public static int JobCount(string? keys) => JobRegistry.Read(keys).Count;
    public static long CascadeBytes(this InstanceRow row) => row.Cascade?.Entries.StorageBytes ?? 0;
    public static bool FromCascade(this Message message) => message.CascadeOrigin;
    public static bool HasCascade(this TurnCommit turn) => turn.FoundationCascade is not null;
    public static string? HeaderTypeData(this TurnCommit turn) => turn.Header?.TypeData;
    public static string? HeaderLabel(this TurnCommit turn, string key) => turn.Header?.Labels.GetValueOrDefault(key);

    public static bool MatchesChildNotice(this Message message, string child, InstanceStatus status, long creation, bool final) =>
        message.Read<FoundationChildNotice>() == new FoundationChildNotice(child, status, null, creation, final);
}
