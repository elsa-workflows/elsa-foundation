namespace Elsa.Serialization.Core;

/// <summary>
/// Keeps a serialized member out of the shape an author selects from: the member is not offered, and a read of it is
/// a validation error on the draft, as a member the value does not declare. A draft with that error cannot become a
/// version. The member is still read and written.
/// </summary>
/// <remarks>
/// Use it for a member that travels on the wire but never holds a value where an author could read it. It is for a
/// member below a result; a result's own output is declared or left out on the activity.
/// <para>
/// It has an effect only where the shape of the declaring type is read. A type with a converter, a conversion
/// contract, number handling or polymorphism has no shape to select from: no member below it is offered, and a read
/// there follows the rules for a member of unknown shape, with or without this attribute. Such a read is admitted,
/// unless the input asks for an explicit conversion, which needs a typed member.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property, Inherited = true)]
public sealed class JsonShapeIgnoreAttribute : Attribute;
