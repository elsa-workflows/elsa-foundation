namespace Elsa.Activities;

/// <summary>
/// Keeps a public property out of the activity's contract: a property of the activity class is then no input, and a
/// property of its result is no output.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class ActivityIgnoreAttribute : Attribute;
