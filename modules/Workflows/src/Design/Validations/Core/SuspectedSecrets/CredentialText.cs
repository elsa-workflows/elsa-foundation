using System.Buffers.Text;
using System.Text.RegularExpressions;

namespace Elsa.Workflows.Design.Validations.Core.SuspectedSecrets;

/// <summary>
/// Recognises credentials in text: by the name a value is given, and by the format of the value. The patterns prefer a false alarm
/// over a miss, except where ordinary workflows would raise one everywhere: a value that is read from elsewhere, such as
/// <c>{{ Variables.Token }}</c>, is never one.
/// </summary>
internal static partial class CredentialText
{
    /// <summary>
    /// Whether a value with this name would be a credential. It covers the headers that the converter refuses on an HTTP
    /// request (Authorization, Proxy-Authorization, Cookie and X-Api-Key).
    /// </summary>
    public static bool IsCredentialName(string? name)
    {
        if (name is null)
            return false;
        var letters = string.Concat(name.Where(char.IsLetter));
        return CredentialName().IsMatch(letters) && !DescribesCredential().IsMatch(letters);
    }

    /// <summary>Whether the text itself is a value: not blank, masked, a switch or read from elsewhere, as by a template or an interpolation.</summary>
    public static bool IsFixed(string text)
    {
        var value = AuthorizationScheme().Replace(Template().Replace(text, ""), "").Trim(' ', '\t', '\r', '\n', '*');
        return value.ToLowerInvariant() is not ("" or "null" or "undefined" or ['{', ..]) && !bool.TryParse(value, out _);
    }

    /// <summary>The kinds of credential that a fixed text or a Liquid template holds.</summary>
    public static IEnumerable<string> FindInText(string text) => Find(text, [LiquidTag().Replace(text, "")]);

    /// <summary>
    /// The kinds of credential that a script holds. In code, <c>password=x</c> and <c>password: x</c> assign a variable
    /// or a property, so those forms count inside its quoted texts and comments only.
    /// </summary>
    public static IEnumerable<string> FindInScript(string script) => Find(script, QuotedTextOrComment().Matches(script).Select(match => match.Groups["value"].Value));

    private static IEnumerable<string> Find(string text, IEnumerable<string> plainTexts)
    {
        // A body written inside a script: "{\"password\":\"x\"}".
        var unescaped = text.Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\'", "'", StringComparison.Ordinal);
        if (Assignment().Matches(unescaped)
            .Concat(XmlValue().Matches(unescaped))
            .Concat(plainTexts.SelectMany(plain => Pair().Matches(plain).Concat(HeaderLine().Matches(plain))))
            .Any(match => IsCredentialName(match.Groups["name"].Value) && IsFixed(match.Groups["value"].Value)))
            yield return SuspectedSecretKinds.NamedValue;
        if (UrlLogin().Matches(text).Any(match => IsFixed(match.Groups["value"].Value)))
            yield return SuspectedSecretKinds.UrlLogin;
        if (Bearer().IsMatch(text) || Basic().Matches(text).Any(match => IsLogin(match.Groups["value"].Value)))
            yield return SuspectedSecretKinds.AuthorizationValue;
        if (text.Contains("PRIVATE KEY-----", StringComparison.Ordinal))
            yield return SuspectedSecretKinds.PrivateKey;
        if (KnownFormat().IsMatch(text))
            yield return SuspectedSecretKinds.KnownFormat;
    }

    /// <summary>Whether a Basic value is "user:password" in base64, and not the next word of a sentence.</summary>
    private static bool IsLogin(string base64) => Base64.IsValid(base64) && Convert.FromBase64String(base64).Contains((byte)':');

    [GeneratedRegex("password|passwd|passphrase|pwd|secret(?!ary)|token(?!s)|credential|authorization|cookie|connectionstring|apikey|(?:access|account|encryption|functions|host|master|private|signing|subscription)key|^(?:pass|sig|jwt)$", RegexOptions.IgnoreCase)]
    private static partial Regex CredentialName();

    // passwordFieldName, tokenUrl, secretId: about a credential, not one. A continuation or cancellation token is no credential.
    [GeneratedRegex("(?:(?:cancellation|continuation|page)token|consent|count|name|id|type|url|uri|endpoint|path|field|header|label|hint|message|policy|length|limit|lifetime|timeout|expiry|expires|expiration|expiresin|version|enabled|required)$", RegexOptions.IgnoreCase)]
    private static partial Regex DescribesCredential();

    // {{ x }}, {% x %} and ${x}, with the name or scheme before it: "ApiKey {{ x }}", "session={{ x }}".
    [GeneratedRegex(@"(?:\b[\w-]{1,64}(?:\s|=\s?))?(?:\{\{.*?(?:\}\}|$)|\{%.*?(?:%\}|$)|\$\{.*(?:\}|$))", RegexOptions.Singleline)]
    private static partial Regex Template();

    [GeneratedRegex(@"^\s*(?:Bearer|Basic)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AuthorizationScheme();

    // password = 'x', "password": "x", headers['X-Api-Key'] = `x`, token === 'x', key ?? 'x', C# @"x"; set('password', 'x'); C# @"{""password"":""x""}".
    // Not typeof token === 'string'.
    [GeneratedRegex("""(?:(?<![\w$-]|\btypeof\s{1,4}[\w$.]{0,64})(?<name>[\w$-]{1,64})|["'`](?<name>[^"'`\r\n]{1,64})["'`](?:\s*\])?)\s*(?:[=!]?==?|=>|:|\|\||\?\?)\s*[@$bfru]{0,2}(?<quote>["'`])(?<value>(?:(?!\k<quote>).){1,4096})|[({]\s*["'`](?<name>[^"'`\r\n]{1,64})["'`]\s*,\s*[@$bfru]{0,2}(?<quote>["'`])(?<value>(?:(?!\k<quote>).){1,4096})|""(?<name>[^"\r\n]{1,64})""\s*:\s*""(?<value>[^"]{1,4096})""", RegexOptions.Singleline)]
    private static partial Regex Assignment();

    // A query string, form body, connection string or settings file. Not SQL that reads a parameter or another table: Token = @Token, a.Token = b.Token.
    [GeneratedRegex("""(?:^|[?&;#,"'`\s])(?<name>(?:[\w.-]{1,64}\.)?(?<last>[\w-]{1,64}))(?:=\s*|\s+=\s*(?![@:?]|\w{1,64}\.\k<last>\b))(?<value>[^&;\s"'`<]+)""")]
    private static partial Regex Pair();

    // X-Api-Key: x, on a line of its own or at the start of a quoted text.
    [GeneratedRegex("""(?:^|[\r\n"'`])[ \t]*(?<name>[\w-]{1,64}):[ \t]*(?<value>[^\r\n"'`]+)""")]
    private static partial Regex HeaderLine();

    // <password>x</password> and <add key="password" value="x"/>.
    [GeneratedRegex("""<(?:[\w.-]{1,64}:)?(?<name>[\w.-]{1,64})(?:\s[^<>]*)?>(?:<!\[CDATA\[)?(?<value>[^<]+?)(?:\]\]>)?</|\b(?:key|name)\s*=\s*["'](?<name>[^"'<>]{1,64})["']\s+value\s*=\s*["'](?<value>[^"'<>]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex XmlValue();

    [GeneratedRegex(@"\{%.*?%\}", RegexOptions.Singleline)]
    private static partial Regex LiquidTag();

    // Comments are matched so that an apostrophe in one does not count as a quote.
    [GeneratedRegex("""(?<value>(?://|(?<!\S)#)[^\r\n]*|/\*.*?(?:\*/|$))|(?<quote>["'`])(?<value>(?:(?!\k<quote>)[^\\]|\\.?)*)(?:\k<quote>|$)""", RegexOptions.Singleline)]
    private static partial Regex QuotedTextOrComment();

    [GeneratedRegex("""://[^/?#\s:@"'`<>]*:(?<value>[^/\s@"'`<>]+)@""")]
    private static partial Regex UrlLogin();

    // At least one digit: "Bearer authentication-schemes" is prose.
    [GeneratedRegex(@"\bBearer\s+(?=[\w.~+/-]*\d)[\w.~+/-]{16}", RegexOptions.IgnoreCase)]
    private static partial Regex Bearer();

    [GeneratedRegex(@"\bBasic\s+(?<value>[A-Za-z0-9+/]{4,}={0,2})", RegexOptions.IgnoreCase)]
    private static partial Regex Basic();

    // JSON Web Token; access keys and tokens of AWS, GitHub, Slack, Google, Stripe and Entra ID; Slack webhooks; Azure Functions keys.
    [GeneratedRegex("""(?<![\w-])eyJ[\w-]{8,}\.[\w-]{8,}\.|\b(?:AKIA|ASIA)[0-9A-Z]{16}\b|\bgh[pousr]_[A-Za-z0-9]{36}|\bgithub_pat_\w{20}|\bxox[a-z]-[\w-]{10}|\bAIza[\w-]{35}|\b[rs]k_live_\w{10}|\b[\w.~-]{3}\dQ~[\w.~-]{31}|hooks\.slack\.com/services/\w|\.azurewebsites\.net/[^\s"'`]{0,512}[?&]code=\w""")]
    private static partial Regex KnownFormat();
}
