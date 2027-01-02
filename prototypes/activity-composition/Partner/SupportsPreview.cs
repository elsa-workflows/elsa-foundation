using Innovation.ActivityComposition;

namespace Partner.Composition;

/// <summary>Example only. The partner models which activities its own preview host can simulate.</summary>
public sealed record SupportsPreview() : BooleanCharacteristic(
    "partner.supports-preview", "Preview available",
    "Every participating activity has a simulator on this host.", Aggregation.All);

public static class PreviewFacts
{
    public static Declarations Create() => new Declarations()
        .FromAttributes<Review>(new("Partner.Review", "1.0.0"))
        .For<SupportsPreview>(new("Elsa.Sequence", "1.0.0"), true, "Can schedule simulated steps.")
        .For<SupportsPreview>(new("Elsa.If", "1.0.0"), true, "Can select a simulated branch.")
        .For<SupportsPreview>(new("Elsa.WriteLine", "1.0.0"), true, "Uses a local console.")
        .For<SupportsPreview>(new("Elsa.Delay", "1.0.0"), false, "No virtual clock is installed.");

    [Characteristic<SupportsPreview>(true, "Uses a simulated review panel.")]
    private sealed class Review;
}
