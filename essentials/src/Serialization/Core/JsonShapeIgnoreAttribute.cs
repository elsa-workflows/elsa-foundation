namespace Elsa.Serialization.Core;

/// <summary>
/// Keeps a serialized member out of the shape an author selects from: the member is not offered, and a read of it is
/// a validation error on the draft, as a member the value does not declare. A draft with that error cannot become a
/// version. The member is still read and written.
/// </summary>
/// <remarks>
/// Use it for a member that travels on the wire but never holds a value where an author could read it. It is for a
/// member below a result; a result's own output is declared or left out on the activity.
/// </remarks>
[AttributeUsage(AttributeTargets.Property, Inherited = true)]
public sealed class JsonShapeIgnoreAttribute : Attribute;
