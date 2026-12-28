namespace Elsa.Activities;

/// <summary>Marks an activity input as required. A C# <c>required</c> property is required without it.</summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class RequiredAttribute : Attribute;
