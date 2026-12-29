using System.Text;

namespace Elsa.Activities;

/// <summary>
/// Names an activity class that declares no key: the first part of its assembly's name, in Pascal case, and the class
/// name. The generator of the C# workflow methods compiles this file too, so that both give a class the same key.
/// </summary>
internal static class ActivityKeyConvention
{
    public static string KeyOf(string assemblyName, string className)
    {
        var owner = new StringBuilder();
        var startsWord = true;
        foreach (var character in assemblyName.Split('.')[0])
        {
            if (!char.IsLetterOrDigit(character))
            {
                startsWord = true;
                continue;
            }

            owner.Append(startsWord ? char.ToUpperInvariant(character) : character);
            startsWord = false;
        }

        return owner.Append('.').Append(className).ToString();
    }
}
