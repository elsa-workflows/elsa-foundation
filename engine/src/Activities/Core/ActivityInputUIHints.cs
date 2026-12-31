namespace Elsa.Activities;

/// <summary>Canonical design-time editor hints for activity inputs.</summary>
public static class ActivityInputUIHints
{
    /// <summary>Offers the options of the input and takes nothing else.</summary>
    public const string Dropdown = "dropdown";

    /// <summary>Offers the options of a text or number input and also takes any other text or number.</summary>
    public const string ComboBox = "combobox";

    public const string CheckList = "checklist";

    /// <summary>A field of several lines that also takes line breaks.</summary>
    public const string MultiLine = "multiline";
}
