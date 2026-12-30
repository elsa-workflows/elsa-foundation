namespace Elsa.Activities;

/// <summary>Canonical design-time editor hints for activity inputs.</summary>
public static class ActivityInputUIHints
{
    /// <summary>Offers the options of the input and takes nothing else.</summary>
    public const string Dropdown = "dropdown";

    /// <summary>Offers the options of a text input and also takes any other text.</summary>
    public const string ComboBox = "combobox";

    public const string CheckList = "checklist";
    public const string MultiLine = "multiline";
}
