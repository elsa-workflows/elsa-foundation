using System.Text.Json.Nodes;

namespace ElsaScript.Cli;

internal sealed class TextLibrary : IScriptExtension
{
    public void Register(Catalog catalog)
    {
        Add("upper", "Convert to invariant uppercase.", text => text.ToUpperInvariant());
        Add("lower", "Convert to invariant lowercase.", text => text.ToLowerInvariant());
        Add("trim", "Remove leading and trailing whitespace.", text => text.Trim());

        void Add(string name, string help, Func<string,string> map) =>
            catalog.Register(new("Text", name, "1.0.0", new(new("String"), new Shape("String")),
                new(["text"], help, "ElsaScript CLI"), Function: args => JsonValue.Create(map(args[0]!.GetValue<string>()))));
    }
}
