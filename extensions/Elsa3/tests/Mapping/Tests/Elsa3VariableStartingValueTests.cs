using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Serialization.Testing;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// Spec 264 (#3122): a converted variable has no starting value when Elsa 3 had none, and otherwise the value Elsa 3
/// gave it, as a <c>Literal</c> publication accepts. A collection whose element type Elsa 4 knows starts from a JSON array
/// and a dictionary from a JSON object; any other type Elsa 4 does not know, a resource aside, is Any and starts from a
/// JSON object or array. Text is never split on commas. A value that cannot start as it did in Elsa 3 is refused with how
/// to fix it.
/// </summary>
public sealed class Elsa3VariableStartingValueTests
{
    private static readonly IObjectConverter ObjectConverter = SerializationServices.ObjectConverter();

    [Fact]
    public async Task A_workflow_variable_without_a_value_has_no_starting_value()
    {
        var result = await ConvertAsync(new Elsa3Variable { Id = "approval", Name = "approval", TypeName = "Object" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var variable = Assert.Single(result.Value!.State.Variables);
        Assert.Equal("approval", variable.ReferenceKey);
        Assert.Null(variable.Default);
    }

    /// <summary>Elsa 3 read a blank starting value as none, whatever the variable's type (#6703).</summary>
    [Theory]
    [InlineData("Object", "")]
    [InlineData("Object", "  ")]
    [InlineData("String", "")]
    [InlineData("Int32", "")]
    [InlineData("List<String>", " ")]
    [InlineData("ObjectDictionary", "")]
    [InlineData("FormFile", "")]
    [InlineData("Acme.Orders.OrderDto, Acme.Orders", "")]
    public async Task A_blank_starting_value_is_none(string typeName, string value)
    {
        var result = await ConvertAsync(new Elsa3Variable { Id = "seen", Name = "Seen", TypeName = typeName, Value = value });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Null(Assert.Single(result.Value!.State.Variables).Default);
    }

    [Fact]
    public async Task A_container_variable_without_a_value_has_no_starting_value()
    {
        var root = Sequence("root", Activity("write", "Elsa.WriteLine", ("text", Literal("hi"))));
        root.AdditionalProperties["variables"] = JsonSerializer.SerializeToElement(new[] { new { id = "local", name = "local", typeName = "String" } });

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var payload = Node(result.Value!.State, "root").Structure!.Payload;
        var variable = Assert.Single(payload.GetProperty("variables").EnumerateArray());
        Assert.Equal("local", variable.GetProperty("referenceKey").GetString());
        Assert.True(!variable.TryGetProperty("default", out var initial) || initial.ValueKind == JsonValueKind.Null, variable.GetRawText());
    }

    public static TheoryData<string, bool, string, string, CollectionKind, string> Values => new()
    {
        { "String", false, "hello", "String", CollectionKind.Single, "\"hello\"" },
        { "Int32", false, "5", "Int32", CollectionKind.Single, "5" },
        { "Boolean", false, "true", "Boolean", CollectionKind.Single, "true" },
        // The corpus names enums by their assembly-qualified CLR type; this host registers the enum.
        { "System.Net.HttpStatusCode, System.Net.Primitives", false, "OK", "System.Net.HttpStatusCode", CollectionKind.Single, "200" },
        // Elsa 3 kept an Object variable's text as it was, JSON or not: it becomes Any holding a JSON string with that text
        // (spec 1228 FR-019).
        { "Object", false, """{"a":1}""", "Any", CollectionKind.Single, "\"{\\\"a\\\":1}\"" },
        // Elsa 3 writes a list as List<T> and an array as T[]: a known element type keeps its type in a collection.
        { "List<String>", false, """["a","b"]""", "String", CollectionKind.List, """["a","b"]""" },
        { "List<Int32>", false, "[1, 2]", "Int32", CollectionKind.List, "[1, 2]" },
        { "List<Object>", false, """[{"a":1}]""", "Any", CollectionKind.List, """[{"a":1}]""" },
        { "String[]", false, """["x"]""", "String", CollectionKind.Array, """["x"]""" },
        { "String", true, """["x","y"]""", "String", CollectionKind.Array, """["x","y"]""" },
        // Items are read as Elsa 3 read them (enums by name) and written for Elsa 4 as plain JSON (the enum's number).
        { "List<System.Net.HttpStatusCode, System.Net.Primitives>", false, """["OK","NotFound"]""", "System.Net.HttpStatusCode", CollectionKind.List, "[200,404]" },
        // Elsa 3's dictionaries: Any holding the parsed object (spec 1228 FR-019).
        { "ObjectDictionary", false, """{"a":1}""", "Any", CollectionKind.Single, """{"a":1}""" },
        { "HttpHeaders", false, """{"Accept":["application/json"]}""", "Any", CollectionKind.Single, """{"Accept":["application/json"]}""" },
        // A type Elsa 4 does not know, a nested collection included, is Any holding the parsed JSON.
        { "List<List<String>>", false, """[["a"],["b"]]""", "Any", CollectionKind.Single, """[["a"],["b"]]""" },
        { "ObjectDictionary[]", false, """[{"a":1}]""", "Any", CollectionKind.Single, """[{"a":1}]""" },
        { "Acme.Orders.Order, Acme", false, """{"id":1}""", "Any", CollectionKind.Single, """{"id":1}""" }
    };

    [Theory]
    [InlineData("{id}")]
    [InlineData("[next]")]
    [InlineData("[1]")]
    public void String_backed_variable_defaults_are_not_parsed_as_documents(string text)
    {
        var registry = Registry();
        registry.RegisterType(typeof(Uri), "System.Uri");
        registry.RegisterType(typeof(StringBackedDefault), typeof(StringBackedDefault).FullName!);
        foreach (var type in new[] { typeof(Uri), typeof(StringBackedDefault) })
        {
            var source = new Elsa3Variable { Id = "v", Name = "v", TypeName = type.FullName!, Value = text };
            Assert.True(Elsa3VariableMapper.TryMap(registry, ObjectConverter, source, out var variable, out var refusal), refusal?.Message);
            Assert.Equal(text, variable.Default!.Value!.Value.GetString());
        }
    }

    [Fact]
    public void Structured_variable_defaults_still_parse_document_text_and_refuse_invalid_numbers()
    {
        var registry = Registry();
        registry.RegisterType(typeof(StructuredDefault), typeof(StructuredDefault).FullName!);
        var source = new Elsa3Variable { Id = "v", Name = "v", TypeName = typeof(StructuredDefault).FullName!, Value = "{\"Count\":5}" };
        Assert.True(Elsa3VariableMapper.TryMap(registry, ObjectConverter, source, out var variable, out var refusal), refusal?.Message);
        Assert.Equal(5, variable.Default!.Value!.Value.GetProperty("count").GetInt32());
        source.Value = "{\"count\":\"5\"}";
        Assert.False(Elsa3VariableMapper.TryMap(registry, ObjectConverter, source, out _, out _));
        source.TypeName = "Int32";
        foreach (var invalid in new[] { "5.0", "\"5\"", "[1]" })
        {
            source.Value = invalid;
            Assert.False(Elsa3VariableMapper.TryMap(registry, ObjectConverter, source, out _, out _));
        }
    }

    private sealed class StructuredDefault { public int Count { get; set; } }
    [JsonConverter(typeof(StringBackedDefaultConverter))]
    private sealed record StringBackedDefault(string Text);
    private sealed class StringBackedDefaultConverter : JsonConverter<StringBackedDefault>
    {
        public override StringBackedDefault Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString()!);
        public override void Write(Utf8JsonWriter writer, StringBackedDefault value, JsonSerializerOptions options) => writer.WriteStringValue(value.Text);
    }

    [Theory]
    [MemberData(nameof(Values))]
    public void A_starting_value_is_the_value_Elsa_3_gave_it_as_a_literal(
        string typeName, bool isArray, string value, string expectedAlias, CollectionKind expectedKind, string expectedJson)
    {
        var source = new Elsa3Variable { Id = "v", Name = "v", TypeName = typeName, IsArray = isArray, Value = value };

        Assert.True(Elsa3VariableMapper.TryMap(Registry(), ObjectConverter, source, out var variable, out var refusal), refusal?.Message);

        Assert.Equal(new TypeReference(expectedAlias, expectedKind), variable.Type);
        var initial = Assert.IsType<ArgumentValue>(variable.Default);
        Assert.Equal("Literal", initial.ExpressionType);
        Assert.Equal(expectedJson, Assert.IsType<JsonElement>(initial.Value).GetRawText());
    }

    [Theory]
    [InlineData("List<String>", "String", CollectionKind.List)]
    [InlineData("List<Object>", "Any", CollectionKind.List)]
    [InlineData("ObjectDictionary", "Any", CollectionKind.Single)]
    [InlineData("HttpHeaders", "Any", CollectionKind.Single)]
    [InlineData("List<List<String>>", "Any", CollectionKind.Single)]
    [InlineData("ObjectDictionary[]", "Any", CollectionKind.Single)]
    [InlineData("Acme.Orders.Order, Acme", "Any", CollectionKind.Single)]
    [InlineData("System.DayOfWeek", "Any", CollectionKind.Single)]
    // A CLR generic name without a resource argument is not a resource: it resolves to its Elsa 4 type.
    [InlineData("System.Collections.Generic.List`1[System.String]", "String", CollectionKind.List)]
    [InlineData("System.Collections.Generic.Dictionary`2[[System.String, System.Private.CoreLib],[System.Object, System.Private.CoreLib]]", "Any", CollectionKind.Dictionary)]
    public void A_variable_without_a_value_gets_the_same_Elsa_4_type(string typeName, string expectedAlias, CollectionKind expectedKind)
    {
        var source = new Elsa3Variable { Id = "v", Name = "v", TypeName = typeName };

        Assert.True(Elsa3VariableMapper.TryMap(Registry(), ObjectConverter, source, out var variable, out _));

        Assert.Equal(new TypeReference(expectedAlias, expectedKind), variable.Type);
        Assert.Null(variable.Default);
    }

    /// <summary>Elsa 3's default storage driver kept the value with the instance, as Elsa 4 does without a storage driver.</summary>
    [Theory]
    [InlineData("Elsa.Workflows.WorkflowInstanceStorageDriver, Elsa.Workflows.Core")]
    [InlineData("Elsa.Workflows.WorkflowInstanceStorageDriver")]
    public void A_variable_on_the_Elsa_3_default_storage_driver_has_no_Elsa_4_storage_driver(string storageDriverTypeName)
    {
        var source = new Elsa3Variable { Id = "v", Name = "v", TypeName = "Object", StorageDriverTypeName = storageDriverTypeName };

        Assert.True(Elsa3VariableMapper.TryMap(Registry(), ObjectConverter, source, out var variable, out _));

        Assert.Null(variable.StorageDriverType);
    }

    /// <summary>A driver of another assembly that shares the type's name is not Elsa 3's default.</summary>
    [Fact]
    public void A_custom_driver_with_the_same_type_name_is_not_the_Elsa_3_default()
    {
        Assert.Equal(Elsa3StorageDriverCorrections.DriverKind.Custom, Elsa3StorageDriverCorrections.Classify("Acme.WorkflowInstanceStorageDriver, Acme"));
        Assert.Equal(Elsa3StorageDriverCorrections.DriverKind.WorkflowInstance, Elsa3StorageDriverCorrections.Classify("WorkflowInstanceStorageDriver"));
    }

    public static TheoryData<string, string, string, string> Refusals => new()
    {
        // Elsa 3 started this one as 0, the type's default, without a warning; it is refused as an authoring mistake.
        { "Int32", "abc", "cannot be converted to its type 'Int32'", "a valid Int32 value" },
        // No comma parsing: the refusal shows a fixed JSON array example, never one built from the value (spec 1237 FR-019).
        { "List<String>", "a, b", "is not a JSON array", """for example ["a", "b"]""" },
        { "List<Int32>", "1, 2", "is not a JSON array", "for example [1, 2]" },
        { "List<Int32>", """["a"]""", "items cannot be converted to 'Int32'", "for example [1, 2]" },
        // Elsa 3 could not read a number from a string either: it started the variable empty with a warning.
        { "List<Int32>", """["5"]""", "items cannot be converted to 'Int32'", "for example [1, 2]" },
        // A file comes only from an upload: a starting value is refused (spec 1247 D4).
        { "FormFile[]", """[{"name":"a.txt"}]""", "a file can only come from an upload", "Files or File output" },
        // A stream or raw bytes is refused whatever its value.
        { "Stream", "abc", "a resource (a stream or raw bytes)", "bytesToBase64" },
        { "ObjectDictionary", "a=1", "is not a JSON object", """for example {"key": "value"}""" },
        { "HttpHeaders", "Accept: text/plain", "is not a JSON object", """for example {"Accept": ["application/json"]}""" },
        // A type Elsa 4 does not know runs as Any, which can only hold a JSON object or array as Elsa 3 had it (spec 264 FR-004).
        { "System.DayOfWeek", "Monday", "is not known in Elsa 4, and the value is not a JSON object or array", "change the variable's type to Object" },
        { "Acme.Orders.Order, Acme", "order-1", "is not known in Elsa 4, and the value is not a JSON object or array", "as a JSON object or array" },
        // A JSON scalar is not an object or array: Elsa 3 read it in a way the converter cannot know, so it is refused too.
        { "Acme.Orders.Order, Acme", "42", "is not known in Elsa 4, and the value is not a JSON object or array", "as a JSON object or array" },
        // A nested collection is Any as well, under the same rule, and its text is never split on commas.
        { "List<List<String>>", "a, b", "is not known in Elsa 4, and the value is not a JSON object or array", "as a JSON object or array" }
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void A_starting_value_that_cannot_start_as_in_Elsa_3_is_refused_with_how_to_fix_it(string typeName, string value, string reason, string fix)
    {
        var source = new Elsa3Variable { Id = "v", Name = "items", TypeName = typeName, Value = value };

        Assert.False(Elsa3VariableMapper.TryMap(Registry(), ObjectConverter, source, out _, out var refusal));
        Assert.Contains("Variable 'items'", refusal!.Message);
        Assert.Contains(reason, refusal.Message);
        Assert.Contains(fix, refusal.Guidance);
    }

    [Theory]
    [InlineData("FormFile", false, "File", CollectionKind.Single)]
    [InlineData("IFormFile", false, "File", CollectionKind.Single)]
    [InlineData("Elsa.Http.Models.FormFile, Elsa.Http", false, "File", CollectionKind.Single)]
    [InlineData("Microsoft.AspNetCore.Http.IFormFile, Microsoft.AspNetCore.Http.Features", false, "File", CollectionKind.Single)]
    [InlineData("FormFile[]", false, "File", CollectionKind.Array)]
    [InlineData("FormFile", true, "File", CollectionKind.Array)]
    [InlineData("List<IFormFile>", false, "File", CollectionKind.List)]
    [InlineData("System.Collections.Generic.List`1[[Microsoft.AspNetCore.Http.IFormFile, Microsoft.AspNetCore.Http.Features]]", false, "File", CollectionKind.List)]
    public async Task A_file_variable_converts_to_the_File_kind(string typeName, bool isArray, string alias, CollectionKind kind)
    {
        var result = await ConvertAsync(new Elsa3Variable { Id = "files", Name = "Files", TypeName = typeName, IsArray = isArray });

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        Assert.True(Elsa3VariableMapper.TryMap(Registry(), ObjectConverter, new Elsa3Variable { Id = "files", Name = "Files", TypeName = typeName, IsArray = isArray },
            out var variable, out _));
        Assert.Equal(alias, variable.Type.Alias);
        Assert.Equal(kind, variable.Type.CollectionKind);
    }

    [Theory]
    [InlineData("Stream")]
    [InlineData("System.IO.Stream, System.Runtime")]
    [InlineData("byte[]")]
    [InlineData("System.Byte[]")]
    // CLR-style generic names carry their type arguments in [[…]].
    [InlineData("System.Collections.Generic.List`1[[System.IO.Stream, System.Private.CoreLib]]")]
    [InlineData("System.Collections.Generic.Dictionary`2[[System.String, System.Private.CoreLib],[Elsa.Http.Models.FormFile, Elsa.Http]]")]
    [InlineData("System.Collections.Generic.List`1[[System.IO.Stream]]")]
    [InlineData("System.Collections.Generic.List`1[System.IO.Stream]")]
    [InlineData("System.Collections.Generic.Dictionary`2[System.String,System.Byte[]]")]
    // An array of a resource as a single-bracket generic argument.
    [InlineData("System.Collections.Generic.List`1[System.IO.Stream[]]")]
    [InlineData("System.Collections.Generic.List`1[[Elsa.Http.Models.FormFile[], Elsa.Http]]")]
    // A file inside another shape (nested, or in a dictionary) has no File shape.
    [InlineData("List<FormFile[]>")]
    public async Task A_resource_variable_is_refused_even_without_a_value(string typeName)
    {
        var result = await ConvertAsync(new Elsa3Variable { Id = "resource", Name = "Resource", TypeName = typeName });

        Assert.False(result.Succeeded);
        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(Elsa3ActivityDiagnosticCodes.VariableValueUnconvertible, refusal.Code);
        Assert.Equal("$.variables[0]", refusal.Path);
        Assert.Contains($"'{typeName}'", refusal.Message);
        Assert.Contains("FormFile variable", refusal.Guidance);
        Assert.Contains("bytesToBase64", refusal.Guidance);
    }

    [Theory]
    [InlineData("Byte")]
    [InlineData("System.Byte, System.Private.CoreLib")]
    public void Byte_with_the_array_flag_is_raw_bytes_and_refused(string typeName)
    {
        var source = new Elsa3Variable { Id = "bytes", Name = "bytes", TypeName = typeName, IsArray = true };

        Assert.False(Elsa3VariableMapper.TryMap(Registry(), ObjectConverter, source, out _, out var refusal));
        Assert.Contains("a resource", refusal!.Message);
        Assert.Contains("bytesToBase64", refusal.Guidance);
    }

    [Fact]
    public async Task A_workflow_variable_whose_value_cannot_start_refuses_the_definition()
    {
        var result = await ConvertAsync(
            new Elsa3Variable { Id = "name", Name = "name", TypeName = "String", Value = "ok" },
            new Elsa3Variable { Id = "count", Name = "count", TypeName = "Object" },
            new Elsa3Variable { Id = "names", Name = "names", TypeName = "List<String>", Value = "a, b" });

        Assert.False(result.Succeeded);
        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(Elsa3ActivityDiagnosticCodes.VariableValueUnconvertible, refusal.Code);
        Assert.Equal("$.variables[2]", refusal.Path);
        Assert.Contains("""["a", "b"]""", refusal.Guidance);
        Assert.Equal("names", refusal.Metadata["VariableName"]);
    }

    [Fact]
    public async Task A_container_variable_whose_value_cannot_start_refuses_the_definition()
    {
        var root = Sequence("root", Activity("write", "Elsa.WriteLine", ("text", Literal("hi"))));
        root.AdditionalProperties["variables"] = JsonSerializer.SerializeToElement(new[] { new { id = "local", name = "local", typeName = "HttpHeaders", value = "x" } });

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root));

        Assert.False(result.Succeeded);
        var refusal = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(Elsa3ActivityDiagnosticCodes.VariableValueUnconvertible, refusal.Code);
        Assert.Contains("Variable 'local'", refusal.Message);
        Assert.Contains("JSON object", refusal.Guidance);
    }

    // Spec 1228 User Story 4, acceptance 3: an unknown JSON type, ObjectDictionary or HttpHeaders converts to Any, the
    // dynamic kind; a JSON starting value stays that JSON, and an Object text starting value becomes a JSON string with
    // the same text. The stored definition names Any.
    [Theory]
    [InlineData("Acme.Orders.Order, Acme", """{"id":1}""", """{"id":1}""")]
    [InlineData("ObjectDictionary", """{"a":1}""", """{"a":1}""")]
    [InlineData("HttpHeaders", """{"X-Test":["1"]}""", """{"X-Test":["1"]}""")]
    [InlineData("Object", "hello", "\"hello\"")]
    public async Task An_unknown_type_ObjectDictionary_HttpHeaders_or_Object_converts_to_Any(string typeName, string value, string expectedJson)
    {
        var result = await ConvertAsync(new Elsa3Variable { Id = "v", Name = "v", TypeName = typeName, Value = value });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var variable = Assert.Single(result.Value!.State.Variables);
        var stored = JsonSerializer.SerializeToElement(variable.Type, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal("Any", stored.GetProperty("alias").GetString());
        Assert.Equal(expectedJson, Assert.IsType<JsonElement>(variable.Default!.Value).GetRawText());
    }

    private static Task<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertAsync(params Elsa3Variable[] variables) =>
        ConversionServices.ConvertAsync(
            RealActivityCatalog.Create(),
            ConversionServices.Definition(Sequence("root", Activity("write", "Elsa.WriteLine", ("text", Literal("hi")))), variables: variables));

    /// <summary>The conversion registry plus an enum alias a host can register.</summary>
    private static IWellKnownTypeRegistry Registry()
    {
        var registry = ConversionServices.TypeRegistry();
        registry.RegisterType(typeof(System.Net.HttpStatusCode), "System.Net.HttpStatusCode");
        return registry;
    }
}
