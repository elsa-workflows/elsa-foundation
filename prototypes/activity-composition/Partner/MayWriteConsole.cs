using Innovation.ActivityComposition;

namespace Partner.Composition;

public sealed record MayWriteConsole() : BooleanCharacteristic(
    "partner.may-write-console", "Console output", "May write to the host console.", Aggregation.Any);

/// <summary>Independent external facts. The host chooses whether to trust them.</summary>
public static class ConsoleFacts
{
    public static Declarations Create() => new Declarations()
        .For<MayWriteConsole>(new("Elsa.WriteLine", "1.0.0"), true, "Writes to the host console.")
        .For<MayWriteConsole>(new("Elsa.Delay", "1.0.0"), false, "No direct console write.")
        .For<MayWriteConsole>(new("Elsa.Sequence", "1.0.0"), false, "No direct console write.")
        .For<MayWriteConsole>(new("Elsa.If", "1.0.0"), false, "No direct console write.")
        .For<MayWriteConsole>(new("Elsa.DispatchWorkflow", "1.0.0"), false, "No direct console write.");
}
