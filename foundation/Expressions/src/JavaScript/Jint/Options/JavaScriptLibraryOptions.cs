namespace Elsa.Expressions.JavaScript.Jint.Options;

/// <summary>
/// One operator-supplied JavaScript library (spec 1252): a file or a piece of text whose top-level functions every
/// JavaScript expression and Run JavaScript script may call as <c>&lt;namespace&gt;.&lt;function&gt;</c>. Host configuration only;
/// it is read and checked once, when the shell starts.
/// </summary>
public sealed class JavaScriptLibraryOptions
{
    /// <summary>The namespace the functions are called under, such as <c>acme</c>. The library's text does not carry it.</summary>
    public string? Namespace { get; set; }

    /// <summary>The library file, read as UTF-8. A relative path resolves against the application's base directory. Give this or <see cref="Text"/>, not both.</summary>
    public string? Path { get; set; }

    /// <summary>The library's text, given inline. Give this or <see cref="Path"/>, not both.</summary>
    public string? Text { get; set; }
}
