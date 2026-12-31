namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Reads physical ticket fields and changes the generation counter of a row.</summary>
public static class JobWitness
{
    public static (string Key, long? Deadline) ReadTicket(string payload)
    {
        var ticket = Json.Read<JobTicket>(payload);
        return (ticket.Key, ticket.Deadline);
    }

    public static InstanceRow WithNextJobGeneration(this InstanceRow row, long? next) => row with { NextJobGeneration = next };
}
