using Innovation.ActivityComposition;

namespace Partner.Composition;

/// <summary>A consumer-defined characteristic. No reference to the Foundation adapters or internal Elsa types.</summary>
public sealed class MayWriteConsole : AnyCharacteristic
{
    public override string Key => "partner.may-write-console";

    public override Fact Inspect(Occurrence occurrence) => occurrence.TypeKey switch
    {
        "Elsa.WriteLine" => new(Answer.Yes, "Writes to the host console."),
        "Elsa.Delay" or "Elsa.Sequence" or "Elsa.If" or "Elsa.DispatchWorkflow" =>
            new(Answer.No, "No direct console write."),
        _ => new(Answer.Unknown, "No console policy for this activity.")
    };
}
