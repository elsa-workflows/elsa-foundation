namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Reads physical ticket fields and changes only the generation counter of a candidate checkpoint.</summary>
public static class JobWitness
{
    public static (string Key, long? Deadline) ReadTicket(string payload)
    {
        var ticket = Json.Read<JobTicket>(payload);
        return (ticket.Key, ticket.Deadline);
    }

    public static long? NextGeneration(InstanceRow row) => row.NextJobGeneration;

    public static InstanceRow WithNextJobGeneration(this InstanceRow row, long? next) => row with { NextJobGeneration = next };

    public static bool IsShapeRefusal(NotSupportedException error) => error is StoreShapeRefusal;
}
