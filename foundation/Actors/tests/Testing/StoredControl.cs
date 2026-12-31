using Elsa.Actors.Storage;
using static Elsa.Actors.Admissions.RootAdmissionWire;

namespace Elsa.Actors.Testing;

/// <summary>Reads the actual direct-message envelope used in the schedule wire checks.</summary>
public static class StoredControl
{
    public static (string Operation, StoredScheduleControl? ScheduleControl) Read(string header)
    {
        var stored = DurableKeyJson.Read<StoredDirect>(header[DirectPrefix.Length..]);
        return (stored.Operation, stored.ScheduleControl);
    }
}
