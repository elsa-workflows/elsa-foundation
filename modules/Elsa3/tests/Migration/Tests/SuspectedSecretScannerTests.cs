using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa3.Migration.Tooling.Report;
using Elsa3.Migration.Tooling.SuspectedSecrets;

namespace Elsa3.Migration.Tests;

public sealed class SuspectedSecretScannerTests
{
    // Every value below is made up. The ones in a real token's format are put together at run time, so that a secret
    // scanner of the repository does not take them for real ones.
    private const string MadeUp = "made-up-value";
    private static readonly string Jwt = string.Join('.', "eyJhbGciOiJub25lIn0", "eyJzdWIiOiJtYWRlLXVwIn0", "bWFkZS11cA");

    [Theory]
    [InlineData("password")]
    [InlineData("ClientSecret")]
    [InlineData("api_key")]
    [InlineData("accessToken")]
    [InlineData("passwordProd")]
    [InlineData("connectionString")]
    public void A_fixed_value_in_an_input_named_after_a_credential_is_reported(string input)
    {
        var found = Assert.Single(ScanInput(input, "Literal", MadeUp));

        Assert.Equal(("orders", 3, "orders-v3", "Acme.Call", "Workflow1:Call1", input, $"$.root.activities[0].{input}", SuspectedSecretKinds.NamedValue),
            (found.DefinitionId, found.Version, found.SourceVersionId, found.ActivityType, found.NodeId, found.Field, found.Path, found.Kind));
    }

    [Theory]
    [InlineData("Authorization")]
    [InlineData("Proxy-Authorization")]
    [InlineData("Cookie")]
    [InlineData("X-Api-Key")]
    [InlineData("Ocp-Apim-Subscription-Key")]
    [InlineData("x-functions-key")]
    public void A_credential_header_with_a_fixed_value_is_reported(string header)
    {
        var headers = new JsonObject { ["Accept"] = "text/plain", [header] = new JsonArray(MadeUp) }.ToJsonString();

        Assert.Equal("requestHeaders", Assert.Single(ScanInput("requestHeaders", "Object", headers)).Field);
    }

    [Theory]
    // JSON, as text and with a template in it; form body; query string; connection string; XML.
    [InlineData("""{"user":"a","login":{"client_secret":"made-up-value"}}""")]
    [InlineData("""{"user":{{ Variables.User }},"password":"made-up-value"}""")]
    [InlineData("grant_type=client_credentials&client_secret=made-up-value")]
    [InlineData("https://api.example.com/orders?page=1&api_key=made-up-value")]
    [InlineData("Server=db.example.com;User Id=app;Password=made-up-value;Encrypt=true")]
    [InlineData("https://app.example.com/callback#access_token=made-up-value")]
    [InlineData("host=db.example.com user=app password=made-up-value")]
    [InlineData("Server=db.example.com; Password = made-up-value;")]
    [InlineData("Server=db.example.com;Password=@made-up-value;")]
    [InlineData("db.password.prod=made-up-value")]
    [InlineData("<password>made]up</password>")]
    [InlineData("USER=app\r\nPASSWORD=made-up-value")]
    [InlineData("Accept: text/plain\r\nX-Api-Key: made-up-value")]
    [InlineData("curl -H 'X-Api-Key: made-up-value' https://api.example.com")]
    [InlineData("""[{"Name":"ApiKey","Value":"made-up-value"}]""")]
    [InlineData("""[{"key":"X-Api-Key","value":["made-up-value"]}]""")]
    [InlineData("<login><user>a</user><ns:password>made-up-value</ns:password></login>")]
    [InlineData("<password><![CDATA[made-up-value]]></password>")]
    [InlineData("""<add key="ApiKey" value="made-up-value"/>""")]
    public void A_credential_in_a_body_or_url_is_reported(string text) =>
        Assert.Equal(SuspectedSecretKinds.NamedValue, Assert.Single(ScanInput("content", "Literal", text)).Kind);

    [Theory]
    [InlineData("JavaScript", "const password = 'made-up-value'; return login(password);")]
    [InlineData("JavaScript", "return { user: 'a', apiKey: `made-up-value` };")]
    [InlineData("JavaScript", "headers['X-Api-Key'] = \"made-up-value\";")]
    [InlineData("JavaScript", "setVariable('ClientSecret', 'made-up-value');")]
    [InlineData("JavaScript", "return token === 'made-up-value';")]
    [InlineData("JavaScript", "return \"{\\\"password\\\":\\\"made-up-value\\\"}\";")]
    [InlineData("JavaScript", "// don't log this\nconst c = 'Server=x;Password=made-up-value';")]
    [InlineData("Python", "# don't log this\nc = 'Server=x;Password=made-up-value'")]
    [InlineData("JavaScript", "/* password=made-up-value */ return 1;")]
    [InlineData("JavaScript", "return 'https://api.example.com?page=1&api_key=made-up-value&size=' + size;")]
    [InlineData("CSharp", "var secrets = new Dictionary<string, string> { { \"password\", \"made-up-value\" } };")]
    [InlineData("CSharp", "var secrets = new Dictionary<string, string> {{\"password\",\"made-up-value\"}};")]
    [InlineData("CSharp", "var body = @\"{\"\"password\"\":\"\"made-up-value\"\"}\";")]
    [InlineData("CSharp", "var password = @\"made-up-value\";")]
    [InlineData("Python", "password = 'made-up-value'")]
    [InlineData("Liquid", "{% assign password = 'made-up-value' %}")]
    public void A_credential_in_a_script_is_reported(string language, string script) =>
        Assert.Equal(SuspectedSecretKinds.NamedValue, Assert.Single(ScanInput("content", language, script)).Kind);

    [Theory]
    [InlineData("JavaScript", " return 'made-up-value'; ")]
    // Typed as a script by mistake: Elsa 3 has no variable that a script reads by its bare name.
    [InlineData("JavaScript", "madeUpValue")]
    [InlineData("JavaScript", "pa$$-made=up,value")]
    [InlineData("JavaScript", "pa;made-up-value;")]
    [InlineData("Liquid", "made-up-value")]
    [InlineData("Liquid", "Bearer made-up-value")]
    [InlineData("Liquid", "{{ Variables.Prefix }}made-up-value")]
    public void A_script_that_only_gives_a_fixed_text_counts_as_that_text(string language, string script) =>
        Assert.Single(ScanInput("password", language, script));

    [Fact]
    public void Credentials_are_recognised_by_their_form_wherever_they_are()
    {
        var formats = new (string Text, string Kind)[]
        {
            ("https://app:made-up-value@example.com/orders", SuspectedSecretKinds.UrlLogin),
            ("Bearer " + "0123456789abcdef0123", SuspectedSecretKinds.AuthorizationValue),
            ("Basic " + Convert.ToBase64String("app:made-up-value"u8), SuspectedSecretKinds.AuthorizationValue),
            ("-----BEGIN RSA " + "PRIVATE KEY-----", SuspectedSecretKinds.PrivateKey),
            (Jwt, SuspectedSecretKinds.KnownFormat),
            ("AKIA" + new string('A', 16), SuspectedSecretKinds.KnownFormat),
            ("ghp" + "_" + new string('a', 36), SuspectedSecretKinds.KnownFormat),
            ("https://hooks.slack" + ".com/services/T0/B0/x", SuspectedSecretKinds.KnownFormat),
        };

        foreach (var (text, kind) in formats)
            foreach (var language in new[] { "Literal", "JavaScript", "Liquid" })
                Assert.Equal(kind, Assert.Single(ScanInput("content", language, $"see {text} here")).Kind);
    }

    [Theory]
    // Names that hold no credential, and values that are empty, a switch or read from elsewhere.
    [InlineData("passwordFieldName", "Literal", "made-up-value")]
    [InlineData("tokenUrl", "Literal", "https://login.example.com/token")]
    [InlineData("maxTokens", "Literal", "1000")]
    [InlineData("tokenCount", "Literal", "3")]
    [InlineData("continuationToken", "Literal", "page-2")]
    [InlineData("cancellationToken", "Literal", "none")]
    [InlineData("password", "Literal", " ")]
    [InlineData("password", "Literal", "null")]
    [InlineData("requirePassword", "Literal", "true")]
    [InlineData("password", "Literal", "********")]
    [InlineData("password", "JavaScript", "getVariable('Password')")]
    [InlineData("password", "Liquid", "{{ Variables.Password }}")]
    [InlineData("password", "Variable", "Password")]
    [InlineData("password", "Secret", "orders-api")]
    [InlineData("authorization", "Liquid", "Bearer {{ Variables.Token }}")]
    [InlineData("content", "JavaScript", "const password = getPassword(); return { password: `${password}`, fields: ['password', 'email'] };")]
    [InlineData("content", "JavaScript", "if (typeof token === 'string') { use(token); }")]
    [InlineData("content", "JavaScript", "if (typeof body.token === 'string') { use(token); }")]
    [InlineData("content", "CSharp", "var token = Deserialize<Token>(json); List<Credential> items = null;")]
    [InlineData("content", "Literal", "UPDATE a SET Password = @p0 FROM a JOIN b ON a.AccessToken = b.AccessToken WHERE Token = @Token OR Token = NULL OR Token = ?")]
    [InlineData("authorization", "Liquid", "ApiKey {{ Variables.Key }}")]
    [InlineData("cookie", "Liquid", "session={{ Variables.Session }}")]
    [InlineData("content", "JavaScript", "const page = 2;token=getToken();\npassword = variables.Password;")]
    [InlineData("content", "JavaScript", "return `https://api.example.com?token=${read({ page: 1 })}`;")]
    [InlineData("content", "CSharp", "return $\"https://api.example.com?token={Variables.Get(\"Token\")}\";")]
    [InlineData("content", "Liquid", "{% assign password = Variables.Password %}{{ password }}")]
    [InlineData("content", "Liquid", """{"password":"{{ Variables["Password"] }}"}""")]
    [InlineData("content", "Literal", """{"password":"{{ Variables.Password }}","token":null,"secretRequired":true}""")]
    [InlineData("content", "Literal", "https://api.example.com/orders?api_key={{ Variables.Key }}&page=1")]
    [InlineData("content", "Literal", "Basic authentication and a Bearer token are supported. Forgot your password? Reset it.")]
    public void What_holds_no_credential_is_not_reported(string input, string language, string text) =>
        Assert.Empty(ScanInput(input, language, text));

    [Fact]
    public void Variables_defaults_and_free_text_are_searched_too()
    {
        var definition = Definition("content", "Literal", "nothing here");
        definition["variables"] = JsonNode.Parse("""[{ "name": "Region", "value": "west" }, { "name": "ApiToken", "typeName": "String", "value": "made-up-value" }]""");
        definition["inputs"] = JsonNode.Parse("""[{ "name": "Password", "type": "String", "defaultValue": "made-up-value" }]""");
        definition["description"] = "Signs in at https://app:made-up-value@example.com.";
        definition["root"]!["activities"]![0]!["metadata"] = JsonNode.Parse($$"""{ "description": "Uses {{Jwt}}" }""");

        Assert.Equal(
            [
                (null, "description", "$.description"),
                (null, "Password", "$.inputs[0]"),
                ("Acme.Call", "metadata", "$.root.activities[0].metadata"),
                (null, "ApiToken", "$.variables[1]"),
            ],
            Scan(definition).OrderBy(found => found.Path, StringComparer.Ordinal).Select(found => (found.ActivityType, found.Field, found.Path)));
    }

    [Fact]
    public void An_activity_embedded_in_a_property_is_named_by_its_own_place()
    {
        var definition = Definition("content", "Literal", "nothing here");
        definition["root"]!["activities"]![0]!["body"] = JsonNode.Parse(
            """{ "id": "Inner", "nodeId": "Workflow1:Inner", "type": "Acme.Inner", "version": 1, "password": { "expression": { "type": "Literal", "value": "made-up-value" } } }""");

        var found = Assert.Single(Scan(definition));

        Assert.Equal(("Acme.Inner", "Workflow1:Inner", "password", "$.root.activities[0].body.password"), (found.ActivityType, found.NodeId, found.Field, found.Path));
    }

    [Fact]
    public void Repetitive_text_does_not_make_the_search_slow()
    {
        var spaces = new string(' ', 200_000);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        foreach (var text in new[] { $"\"a\"{spaces}x", $"'a'{spaces}x", string.Concat(Enumerable.Repeat("eyJ-", 50_000)), "x\"" + string.Concat(Enumerable.Repeat("\\\"", 50_000)), "x\"" + string.Concat(Enumerable.Repeat("\\\"", 50_000)) + "\\", string.Concat(Enumerable.Repeat("a {{", 50_000)), new string('{', 200_000), string.Concat(Enumerable.Repeat(".azurewebsites.net/", 20_000)) })
            foreach (var language in new[] { "Literal", "JavaScript" })
                ScanInput("password", language, text);

        // About a second; a pattern whose cost grows with the square of the length takes minutes.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), watch.Elapsed.ToString());
    }

    [Fact]
    public void A_field_is_reported_once_per_kind_and_nothing_of_its_content_is_kept()
    {
        var body = $$"""{"{{MadeUp}}password":"{{MadeUp}}","secret":"{{MadeUp}}","next":"Bearer {{Jwt}}"}""";

        var found = ScanInput("content", "Literal", body);

        Assert.Equal([SuspectedSecretKinds.AuthorizationValue, SuspectedSecretKinds.KnownFormat, SuspectedSecretKinds.NamedValue], found.Select(item => item.Kind).Order(StringComparer.Ordinal));
        var written = JsonSerializer.Serialize(found);
        Assert.DoesNotContain(MadeUp, written, StringComparison.Ordinal);
        Assert.DoesNotContain(Jwt[..8], written, StringComparison.Ordinal);
    }

    private static IReadOnlyList<ReportSuspectedSecret> ScanInput(string input, string language, string text) => Scan(Definition(input, language, text));

    private static IReadOnlyList<ReportSuspectedSecret> Scan(JsonObject definition) =>
        SuspectedSecretScanner.Scan(JsonSerializer.SerializeToElement(definition));

    private static JsonObject Definition(string input, string language, string text) => new()
    {
        ["id"] = "orders-v3",
        ["definitionId"] = "orders",
        ["name"] = "Orders",
        ["version"] = 3,
        ["root"] = new JsonObject
        {
            ["id"] = "Flowchart1",
            ["nodeId"] = "Workflow1:Flowchart1",
            ["type"] = "Elsa.Flowchart",
            ["version"] = 1,
            ["activities"] = new JsonArray(new JsonObject
            {
                ["id"] = "Call1",
                ["nodeId"] = "Workflow1:Call1",
                ["type"] = "Acme.Call",
                ["version"] = 1,
                [input] = new JsonObject { ["typeName"] = "String", ["expression"] = new JsonObject { ["type"] = language, ["value"] = text } }
            })
        }
    };
}
