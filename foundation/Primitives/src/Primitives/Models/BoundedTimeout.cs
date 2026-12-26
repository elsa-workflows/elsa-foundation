using System.Text.Json.Nodes;

namespace Elsa.Primitives.Models;

/// <summary>Reads a positive timeout from a JSON scalar without choosing the caller's deadline.</summary>
public static class BoundedTimeout
{
    /// <summary>The longest timeout an input may give: one day.</summary>
    public static readonly TimeSpan OneDay = TimeSpan.FromDays(1);

    /// <summary>
    /// A timeout as milliseconds (a number, or a string of one) or a time span (<c>c</c> format with a colon, as
    /// <c>00:00:30</c>, or ISO 8601, as <c>PT30S</c>), positive and at most <paramref name="max"/>; null for an unbound one.
    /// False for anything else. A number is read by its JSON kind, whatever CLR value an expression put behind it.
    /// </summary>
    public static bool TryParse(JsonNode? value, TimeSpan max, out TimeSpan? timeout)
    {
        timeout = null;
        if (value is null) return true;
        if (value is not JsonValue scalar) return false;
        var text = scalar.GetValueKind() switch
        {
            System.Text.Json.JsonValueKind.Number => scalar.ToJsonString(),
            System.Text.Json.JsonValueKind.String => scalar.TryGetValue<string>(out var s) ? s : null,
            _ => null,
        };
        if (text is null) return false;
        TimeSpan span;
        if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var milliseconds))
        {
            // Refused before the conversion, which overflows on a large negative number.
            if (!double.IsFinite(milliseconds) || milliseconds <= 0 || milliseconds > max.TotalMilliseconds) return false;
            span = TimeSpan.FromMilliseconds(milliseconds);
        }
        else if (!(text.Contains(':') && TimeSpan.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out span)) && !TryIso(text, out span)) return false;
        if (span <= TimeSpan.Zero || span > max) return false;
        timeout = span;
        return true;

        static bool TryIso(string text, out TimeSpan span)
        {
            try { span = System.Xml.XmlConvert.ToTimeSpan(text); return true; }
            // A duration too long for a TimeSpan is refused as a malformed one is.
            catch (Exception refused) when (refused is FormatException or OverflowException) { span = default; return false; }
        }
    }
}
