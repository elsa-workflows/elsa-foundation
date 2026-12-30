using System.Buffers.Text;
using System.Text.RegularExpressions;

namespace Elsa3.Migration.Tooling.SuspectedSecrets;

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

    /// <summary>Whether the text itself is a value: not blank, masked, a switch or only a reference to something else.</summary>
    public static bool IsFixed(string text)
    {
        var value = AuthorizationScheme().Replace(Placeholder().Replace(text, ""), "").Trim(' ', '\t', '\r', '\n', '*');
        return value is not ("" or "null" or "undefined") && !bool.TryParse(value, out _);
    }

    /// <summary>The kinds of credential the text holds.</summary>
    public static IEnumerable<string> Find(string text)
    {
        text = Template().Replace(text, "");
        if (Assignment().Matches(text).Concat(Pair().Matches(text)).Concat(XmlElement().Matches(text))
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

    [GeneratedRegex("password|passwd|passphrase|pwd|secret|token(?!s)|credential|authorization|cookie|connectionstring|apikey|(?:access|account|encryption|functions|host|master|private|signing|subscription)key|^(?:pass|sig|jwt)$", RegexOptions.IgnoreCase)]
    private static partial Regex CredentialName();

    // passwordFieldName, tokenUrl, secretId: about a credential, not one.
    [GeneratedRegex("(?:name|id|type|url|uri|endpoint|path|field|header|label|hint|message|policy|length|limit|lifetime|timeout|expiry|expires|expiration|expiresin|version|enabled|required)$", RegexOptions.IgnoreCase)]
    private static partial Regex DescribesCredential();

    // Liquid and JavaScript templates. Only expression text is taken out, never the text around it.
    [GeneratedRegex(@"\{\{[^{}]*\}\}|\$\{[^{}]*\}")]
    private static partial Regex Template();

    // The same, and a C# or Python interpolation such as {token}.
    [GeneratedRegex(@"\$?\{{1,2}[^{}]*\}{1,2}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"^\s*(?:Bearer|Basic)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AuthorizationScheme();

    // password = 'x', "password": "x", headers['X-Api-Key'] = `x`, token === 'x', key ?? 'x', set('password', 'x').
    [GeneratedRegex("""(?:(?<![\w$-])(?<name>[\w$-]{1,64})|["'`](?<name>[^"'`\r\n]{1,64})["'`]\s*\]?)\s*(?:[=!]?==?|=>|:|\|\||\?\?)\s*(?<quote>["'`])(?<value>(?:(?!\k<quote>)[^\\]|\\.){1,4096})|[({]\s*["'`](?<name>[^"'`\r\n]{1,64})["'`]\s*,\s*(?<quote>["'`])(?<value>(?:(?!\k<quote>)[^\\]|\\.){1,4096})""", RegexOptions.Singleline)]
    private static partial Regex Assignment();

    // A query string, form body or connection string: name=value after the start, a quote or a separator.
    [GeneratedRegex("""(?:^|[?&;"'`])\s*(?<name>[\w.-]{1,64})=(?<value>[^&;\s"'`<]+)""")]
    private static partial Regex Pair();

    [GeneratedRegex(@"<(?:[\w.-]{1,64}:)?(?<name>[\w.-]{1,64})(?:\s[^<>]*)?>(?<value>[^<]+)</")]
    private static partial Regex XmlElement();

    [GeneratedRegex("""://[^/\s:@"'`<>]*:(?<value>[^/\s@"'`<>]+)@""")]
    private static partial Regex UrlLogin();

    // At least one digit: "Bearer authentication-schemes" is prose.
    [GeneratedRegex(@"\bBearer\s+(?=[\w.~+/-]*\d)[\w.~+/-]{16}", RegexOptions.IgnoreCase)]
    private static partial Regex Bearer();

    [GeneratedRegex(@"\bBasic\s+(?<value>[A-Za-z0-9+/]{4,}={0,2})", RegexOptions.IgnoreCase)]
    private static partial Regex Basic();

    // JSON Web Token; access keys and tokens of AWS, GitHub, Slack, Google, Stripe and Entra ID; Slack webhooks; Azure Functions keys.
    [GeneratedRegex("""\beyJ[\w-]{8,}\.[\w-]{8,}\.|\b(?:AKIA|ASIA)[0-9A-Z]{16}\b|\bgh[pousr]_[A-Za-z0-9]{36}|\bgithub_pat_\w{20}|\bxox[a-z]-[\w-]{10}|\bAIza[\w-]{35}|\b[rs]k_live_\w{10}|\b[\w.~-]{3}\dQ~[\w.~-]{31}|hooks\.slack\.com/services/\w|\.azurewebsites\.net/[^\s"'`]{0,512}[?&]code=\w""")]
    private static partial Regex KnownFormat();
}
