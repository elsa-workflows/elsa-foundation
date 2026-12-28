using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Expressions.JavaScript.Services;
using Elsa.Expressions.Liquid.Services;
using Elsa.Expressions.Services;
using Xunit;

namespace Elsa.Expressions.Tests;

public sealed class ExpressionToolingProviderContractTests
{
    [Fact]
    public void Resolver_routes_expression_types_case_insensitively_and_rejects_duplicates()
    {
        var javascript = new JavaScriptExpressionToolingProvider();
        var resolver = new ExpressionToolingProviderResolver([javascript]);

        Assert.Same(javascript, resolver.Find("JavaScript"));
        Assert.Same(javascript, resolver.Find("javascript"));
        Assert.Null(resolver.Find("Liquid"));
        Assert.Throws<ArgumentException>(() => resolver.Find(" "));
        Assert.Throws<ArgumentException>(() => new ExpressionToolingProviderResolver([javascript, new JavaScriptExpressionToolingProvider()]));
    }

    [Fact]
    public async Task Providers_accept_a_case_variant_of_their_own_expression_type()
    {
        var javascript = await new JavaScriptExpressionToolingProvider().ValidateAsync(new(CreateScope("javascript", []), "1 + 1"), CancellationToken.None);
        var liquid = await new LiquidExpressionToolingProvider().ValidateAsync(new(CreateScope("liquid", []), "{{ 1 }}"), CancellationToken.None);

        Assert.NotEqual(ExpressionToolingOutcomeState.Incompatible, javascript.State);
        Assert.NotEqual(ExpressionToolingOutcomeState.Incompatible, liquid.State);
    }

    [Fact]
    public async Task Providers_return_only_context_symbols_and_never_need_an_evaluator()
    {
        var provider = new JavaScriptExpressionToolingProvider();
        var scope = CreateScope("JavaScript", [new("input-name", "input", ExpressionSymbolKind.WorkflowInput, Documentation: "Visible input")]);

        var completion = await provider.GetCompletionsAsync(new(scope, "args.inp", new(0, 8)), CancellationToken.None);

        Assert.Equal(ExpressionToolingOutcomeState.Success, completion.State);
        Assert.Equal("input", Assert.Single(completion.Payload!.Items).Label);
    }

    [Fact]
    public async Task JavaScript_completes_and_hovers_bounded_nested_metadata()
    {
        var provider = new JavaScriptExpressionToolingProvider();
        var customerShape = new ExpressionValueShape(
            "Customer",
            ExpressionValueKind.Object,
            Members:
            [
                new("Name", new("String", ExpressionValueKind.Scalar, false), "Customer name."),
                new("Address", new("Address", ExpressionValueKind.Object, Members:
                [
                    new("City", new("String", ExpressionValueKind.Scalar, false))
                ]))
            ]);
        var scope = CreateScope("JavaScript", [new("customer", "customer", ExpressionSymbolKind.WorkflowInput, customerShape)]);

        var completion = await provider.GetCompletionsAsync(
            new(scope, "args.customer.Addr", new(0, "args.customer.Addr".Length)),
            CancellationToken.None);
        var nested = await provider.GetCompletionsAsync(
            new(scope, "args.customer.Address.C", new(0, "args.customer.Address.C".Length)),
            CancellationToken.None);
        var hover = await provider.GetHoverAsync(
            new(scope, "args.customer.Name", new(0, "args.customer.Name".Length)),
            CancellationToken.None);

        Assert.Equal("Address", Assert.Single(completion.Payload!.Items).Label);
        Assert.Equal("City", Assert.Single(nested.Payload!.Items).Label);
        Assert.Contains("Customer name.", hover.Payload!.Contents, StringComparison.Ordinal);
    }

    [Fact]
    public async Task JavaScript_projects_visible_variables_to_the_variables_namespace_without_generated_getters()
    {
        // Spec 1222 FR-035a, FR-036: completions use variables.X; the runtime has no get<Name>() accessor to complete.
        var provider = new JavaScriptExpressionToolingProvider();
        var customerShape = new ExpressionValueShape(
            "Customer",
            ExpressionValueKind.Object,
            Members: [new("name", new("String", ExpressionValueKind.Scalar, false), "Customer name.")]);
        var scope = CreateScope("JavaScript", [
            new("current-value", "currentValue", ExpressionSymbolKind.Variable, new("Int32")),
            new("customer", "customer", ExpressionSymbolKind.Variable, customerShape)
        ]);

        var root = await provider.GetCompletionsAsync(new(scope, "getCur", new(0, 6)), CancellationToken.None);
        var member = await provider.GetCompletionsAsync(new(scope, "variables.current", new(0, 17)), CancellationToken.None);
        var nested = await provider.GetCompletionsAsync(
            new(scope, "variables.customer.na", new(0, "variables.customer.na".Length)),
            CancellationToken.None);
        var hover = await provider.GetHoverAsync(
            new(scope, "variables.customer.name", new(0, "variables.customer.name".Length)),
            CancellationToken.None);

        Assert.DoesNotContain(root.Payload!.Items, item => item.Label.StartsWith("getCur", StringComparison.Ordinal));
        Assert.Equal("currentValue", Assert.Single(member.Payload!.Items).Label);
        Assert.Equal("name", Assert.Single(nested.Payload!.Items).Label);
        Assert.Contains("Customer name.", hover.Payload!.Contents, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_function_hover_starts_with_its_signature()
    {
        // A signature already names the function, so it is the whole first line.
        var provider = new JavaScriptExpressionToolingProvider();
        var scope = CreateScope("JavaScript", [
            new("lookup", "lookup", ExpressionSymbolKind.Function, Documentation: "Looks a value up.", Signatures: [new("lookup(key)")])
        ]);

        var hover = await provider.GetHoverAsync(new(scope, "lookup", new(0, "lookup".Length)), CancellationToken.None);

        Assert.Equal("lookup(key)", hover.Payload!.Contents.Split(Environment.NewLine)[0]);
    }

    [Fact]
    public async Task Every_built_in_function_completes_and_deepClone_hovers_with_its_signature()
    {
        // Spec 1223 FR-003, issue #6215: the function catalog offers every built-in, so none is missing from Studio.
        var provider = new JavaScriptExpressionToolingProvider();
        var scope = CreateScope("JavaScript", []);

        foreach (var name in JavaScriptBuiltInFunctions.Names)
        {
            var completion = await provider.GetCompletionsAsync(new(scope, name, new(0, name.Length)), CancellationToken.None);
            Assert.Contains(completion.Payload!.Items, item => item.Label == name);
        }

        var hover = await provider.GetHoverAsync(new(scope, "deepClone", new(0, "deepClone".Length)), CancellationToken.None);
        Assert.Equal("deepClone(value)", hover.Payload!.Contents.Split(Environment.NewLine)[0]);
        Assert.Contains("deep copy", hover.Payload.Contents, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Member_hover_keeps_its_name_when_the_type_name_starts_with_it()
    {
        var shape = new ExpressionValueShape("Order", ExpressionValueKind.Object,
            Members: [new("Date", new("DateTime", ExpressionValueKind.Scalar, false), "Placed on.")]);
        var symbol = new ExpressionSymbol("order", "order", ExpressionSymbolKind.Variable, shape);

        var javascript = await new JavaScriptExpressionToolingProvider().GetHoverAsync(
            new(CreateScope("JavaScript", [symbol]), "variables.order.Date", new(0, "variables.order.Date".Length)), CancellationToken.None);
        var liquid = await new LiquidExpressionToolingProvider().GetHoverAsync(
            new(CreateScope("Liquid", [symbol]), "{{ order.Date }}", new(0, "{{ order.Date".Length)), CancellationToken.None);

        Assert.StartsWith("Date: DateTime" + Environment.NewLine, javascript.Payload!.Contents, StringComparison.Ordinal);
        Assert.StartsWith("Date: DateTime" + Environment.NewLine, liquid.Payload!.Contents, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Typed_variable_members_complete_after_variables_dot_and_never_produce_member_diagnostics()
    {
        const string note = "From the declared type `shop.address`; the stored value may differ.";
        var provider = new JavaScriptExpressionToolingProvider();
        var customerShape = new ExpressionValueShape("shop.address", ExpressionValueKind.Object,
            Members: [new("city", new("String", ExpressionValueKind.Scalar, false), note),
                new("home", new("shop.street", ExpressionValueKind.Object, Members: [new("street", new("String", ExpressionValueKind.Scalar, false), note)]), note)]);
        var scope = CreateScope("JavaScript", [new("customer", "customer", ExpressionSymbolKind.Variable, customerShape)]);

        var completion = await provider.GetCompletionsAsync(new(scope, "variables.customer.ci", new(0, 21)), CancellationToken.None);
        var validation = await provider.ValidateAsync(new(scope, "variables.customer.cty"), CancellationToken.None);
        var hover = await provider.GetHoverAsync(new(scope, "variables.customer.city", new(0, 23)), CancellationToken.None);

        var nested = await provider.GetCompletionsAsync(new(scope, "variables.customer.home.", new(0, 24)), CancellationToken.None);
        Assert.Equal("street", Assert.Single(nested.Payload!.Items).Label);
        var item = Assert.Single(completion.Payload!.Items);
        Assert.Equal("city", item.Label);
        Assert.Equal("String", item.Detail);
        Assert.Equal(note, item.Documentation);
        Assert.Empty(validation.Payload!.Diagnostics);
        Assert.Contains("the stored value may differ", hover.Payload!.Contents, StringComparison.Ordinal);
        Assert.StartsWith("city: String" + Environment.NewLine, hover.Payload.Contents, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Typed_collection_items_complete_after_an_index_and_never_produce_member_diagnostics()
    {
        const string note = "From the declared type `shop.address`; the stored value may differ.";
        var provider = new JavaScriptExpressionToolingProvider();
        var address = new ExpressionValueShape("shop.address", ExpressionValueKind.Object,
            Members: [new("city", new("String", ExpressionValueKind.Scalar, false), note),
                new("home", new("shop.street", ExpressionValueKind.Object, Members: [new("street", new("String", ExpressionValueKind.Scalar, false), note)]), note)]);
        var scope = CreateScope("JavaScript", [
            new("orders", "orders", ExpressionSymbolKind.Variable, new("shop.address", ExpressionValueKind.Array, Item: address)),
            new("lookup", "lookup", ExpressionSymbolKind.Variable, new("shop.address", ExpressionValueKind.Map, Key: new("String"), Value: address))
        ]);
        async Task<string[]> Labels(string source) =>
            (await provider.GetCompletionsAsync(new(scope, source, new(0, source.Length)), CancellationToken.None)).Payload!.Items.Select(x => x.Label).Order().ToArray();

        Assert.Equal(["city", "home"], await Labels("variables.orders[0]."));
        Assert.Equal(["city"], await Labels("variables.orders[i + 1].ci"));
        Assert.Equal(["street"], await Labels("variables.orders[0].home."));
        Assert.Equal(["city", "home"], await Labels("variables.lookup[\"north.east\"]."));
        Assert.Equal(["city", "home"], await Labels("variables[\"orders\"][0]."));
        Assert.Equal(["city", "home"], await Labels("total(variables.orders[0]."));
        Assert.Empty(await Labels("variables.orders."));
        Assert.Empty(await Labels("variables.orders[0]"));

        var item = (await provider.GetCompletionsAsync(new(scope, "variables.orders[0].ci", new(0, 22)), CancellationToken.None)).Payload!.Items.Single();
        Assert.Equal("String", item.Detail);
        Assert.Equal(note, item.Documentation);
        var hover = await provider.GetHoverAsync(new(scope, "variables.orders[0].city", new(0, 24)), CancellationToken.None);
        Assert.Contains("the stored value may differ", hover.Payload!.Contents, StringComparison.Ordinal);
        // Hover on the collection itself names the collection, not a member after the index.
        foreach (var (text, at) in new[] { ("variables.orders[0]", 13), ("variables.orders[0].city", 13), ("variables.lookup[\"k\"]", 13) })
        {
            var collection = await provider.GetHoverAsync(new(scope, text, new(0, at)), CancellationToken.None);
            Assert.StartsWith(text[10..text.IndexOf('[')], collection.Payload!.Contents, StringComparison.Ordinal);
        }
        var validation = await provider.ValidateAsync(new(scope, "variables.orders[0].cty + variables.lookup[\"k\"].home.stret"), CancellationToken.None);
        Assert.Empty(validation.Payload!.Diagnostics);
    }

    [Fact]
    public async Task Typed_callback_item_hover_keeps_the_declared_type_note_without_member_diagnostics()
    {
        var provider = new JavaScriptExpressionToolingProvider();
        var scope = CreateCallbackScope();
        const string source = "variables.orders.filter(order => order.city)";
        var offset = source.IndexOf("city", StringComparison.Ordinal) + 2;

        var hover = await provider.GetHoverAsync(new(scope, source, new(0, offset)), CancellationToken.None);
        var validation = await provider.ValidateAsync(new(scope, "variables.orders.filter(order => order.cty)"), CancellationToken.None);

        Assert.StartsWith("city: String" + Environment.NewLine, hover.Payload!.Contents, StringComparison.Ordinal);
        Assert.Contains(CallbackTypeNote, hover.Payload.Contents, StringComparison.Ordinal);
        Assert.Empty(validation.Payload!.Diagnostics);
    }

    [Theory]
    [InlineData("variables.orders.map(o => o.", "city", "home")]
    [InlineData("variables.orders.filter(order => order.ci", "city")]
    [InlineData("variables.orders.reduce((total, order) => order.", "city", "home")]
    [InlineData("variables.orders.map(function (order) { return order.", "city", "home")]
    [InlineData("variables.orders.map(order => {\n return order.home.", "street")]
    [InlineData("variables.orders.map(item => { var item; return item.", "city", "home")]
    [InlineData("variables.orders.map(item => `Hello ${item.", "city", "home")]
    public async Task Typed_collection_items_complete_inside_the_callback_body(string source, params string[] labels)
    {
        var provider = new JavaScriptExpressionToolingProvider();
        var lines = source.Split('\n');
        var completion = await provider.GetCompletionsAsync(
            new(CreateCallbackScope(), source, new(lines.Length - 1, lines[^1].Length)), CancellationToken.None);

        Assert.Equal(labels, completion.Payload!.Items.Select(item => item.Label).ToArray());
        Assert.All(completion.Payload.Items, item => Assert.Equal(CallbackTypeNote, item.Documentation));
    }

    [Theory]
    [InlineData("variables.orders.map((item, index) => index.")]
    [InlineData("variables.orders.reduce((total, item) => total.")]
    [InlineData("variables.orders.unknownMethod(item => item.")]
    [InlineData("variables.lookup.map(item => item.")]
    [InlineData("variables.orders.map(item => { { const item = {}; return item.")]
    [InlineData("variables.orders.map(item => { function inner() { if (true) { var item = {}; } return item.")]
    public async Task Callback_completion_leaves_untyped_and_shadowed_parameters_unbound(string source)
    {
        var provider = new JavaScriptExpressionToolingProvider();
        var result = await provider.GetCompletionsAsync(new(CreateCallbackScope(), source, new(0, source.Length)), CancellationToken.None);
        Assert.Empty(result.Payload!.Items);
    }

    [Fact]
    public async Task A_binding_in_another_switch_case_shadows_the_callback_item()
    {
        var provider = new JavaScriptExpressionToolingProvider();
        var scope = CreateCallbackScope();
        const string source = "variables.orders.map(item => { switch (mode) { case 0: return item.city; case 1: const item = {}; } })";
        var member = source.IndexOf("city", StringComparison.Ordinal);

        var completion = await provider.GetCompletionsAsync(new(scope, source, new(0, member)), CancellationToken.None);
        var hover = await provider.GetHoverAsync(new(scope, source, new(0, member + 2)), CancellationToken.None);

        Assert.Empty(completion.Payload!.Items);
        Assert.Empty(hover.Payload!.Contents);
    }

    [Fact]
    public async Task A_switch_discriminant_still_sees_the_callback_item()
    {
        var provider = new JavaScriptExpressionToolingProvider();
        const string source = "variables.orders.map(item => { switch (item.city) { default: const item = {}; } })";
        var member = source.IndexOf("city", StringComparison.Ordinal);
        var completion = await provider.GetCompletionsAsync(new(CreateCallbackScope(), source, new(0, member)), CancellationToken.None);

        Assert.Equal(["city", "home"], completion.Payload!.Items.Select(item => item.Label));
    }

    [Theory]
    [InlineData("variables.orders.map(item => [\"item.city\"].length)")]
    [InlineData("variables.orders.map(item => ({ data: 1 })./* item.city */data)")]
    [InlineData("variables.orders.reduce((total = item.city, item) => total, undefined)")]
    [InlineData("variables.orders.map(item => class item { static property = item.city; })")]
    [InlineData("variables.orders.map(item => { { return item.city; const item = {}; } }); const broken =")]
    public async Task Callback_item_hover_requires_member_syntax_and_a_bound_item_at_the_cursor(string source)
    {
        var provider = new JavaScriptExpressionToolingProvider();
        var member = source.IndexOf("city", StringComparison.Ordinal);
        var hover = await provider.GetHoverAsync(new(CreateCallbackScope(), source, new(0, member + 2)), CancellationToken.None);

        Assert.Empty(hover.Payload!.Contents);
    }

    private const string CallbackTypeNote = "From the declared type `shop.address`; the stored value may differ.";

    private static ExpressionToolingRequestScope CreateCallbackScope()
    {
        var item = new ExpressionValueShape("shop.address", ExpressionValueKind.Object,
            Members: [new("city", new("String", ExpressionValueKind.Scalar, false), CallbackTypeNote),
                new("home", new("shop.street", ExpressionValueKind.Object,
                    Members: [new("street", new("String", ExpressionValueKind.Scalar, false), CallbackTypeNote)]), CallbackTypeNote)]);
        return CreateScope("JavaScript", [
            new("orders", "orders", ExpressionSymbolKind.Variable, new("shop.address", ExpressionValueKind.Array, Item: item)),
            new("lookup", "lookup", ExpressionSymbolKind.Variable, new("shop.address", ExpressionValueKind.Map, Value: item))
        ]);
    }

    [Fact]
    public async Task Providers_resolve_dotted_activity_results_as_nested_namespaces()
    {
        var symbol = new ExpressionSymbol(
            "activity-result:producer:output",
            "producer.output",
            ExpressionSymbolKind.ActivityResult,
            new("String", ExpressionValueKind.Scalar, false),
            "Producer output.");

        var javascript = new JavaScriptExpressionToolingProvider();
        var javascriptScope = CreateScope("JavaScript", [symbol]);
        var javascriptCompletion = await javascript.GetCompletionsAsync(
            new(javascriptScope, "args.producer.", new(0, "args.producer.".Length)),
            CancellationToken.None);
        var javascriptHover = await javascript.GetHoverAsync(
            new(javascriptScope, "args.producer.output", new(0, "args.producer.output".Length)),
            CancellationToken.None);

        var liquid = new LiquidExpressionToolingProvider();
        var liquidScope = CreateScope("Liquid", [symbol]);
        var liquidCompletion = await liquid.GetCompletionsAsync(
            new(liquidScope, "producer.", new(0, "producer.".Length)),
            CancellationToken.None);
        var liquidHover = await liquid.GetHoverAsync(
            new(liquidScope, "{{ producer.output }}", new(0, "{{ producer.output".Length)),
            CancellationToken.None);

        Assert.Equal("output", Assert.Single(javascriptCompletion.Payload!.Items).Label);
        Assert.Contains("Producer output.", javascriptHover.Payload!.Contents, StringComparison.Ordinal);
        Assert.StartsWith("output: String" + Environment.NewLine, javascriptHover.Payload.Contents, StringComparison.Ordinal);
        Assert.StartsWith("output: String" + Environment.NewLine, liquidHover.Payload!.Contents, StringComparison.Ordinal);
        Assert.Contains(liquidCompletion.Payload!.Items, item => item.Label == "output");
    }

    [Fact]
    public async Task Liquid_reports_unclosed_output_without_rendering()
    {
        var provider = new LiquidExpressionToolingProvider();
        var scope = CreateScope("Liquid", []);

        var result = await provider.ValidateAsync(new(scope, "Hello {{ name"), CancellationToken.None);

        Assert.Equal(ExpressionToolingOutcomeState.Success, result.State);
        Assert.Equal("Liquid/Syntax", Assert.Single(result.Payload!.Diagnostics).Code);
    }

    [Theory]
    [InlineData("{{ name | uppercase }}")]
    [InlineData("{{ name | date: '%Y' }}")]
    public async Task Liquid_reports_a_filter_a_template_cannot_use(string source)
    {
        var scope = CreateScope("Liquid", []);

        var result = await new LiquidExpressionToolingProvider().ValidateAsync(new(scope, source), CancellationToken.None);

        Assert.Equal("Liquid/Filter", Assert.Single(result.Payload!.Diagnostics).Code);
    }

    [Fact]
    public async Task Liquid_completes_only_the_filters_a_template_can_use()
    {
        const string source = "{{ value | ";
        var scope = CreateScope("Liquid", []);

        var result = await new LiquidExpressionToolingProvider().GetCompletionsAsync(new(scope, source, new(0, source.Length)), CancellationToken.None);

        var filters = result.Payload!.Items.Where(item => item.Kind == ExpressionSymbolKind.Filter).Select(item => item.Label).ToArray();
        Assert.Contains("base64", filters);
        Assert.DoesNotContain("date", filters);
    }

    [Fact]
    public async Task Liquid_exposes_the_composed_Fluid_tags_and_filters()
    {
        var provider = new LiquidExpressionToolingProvider();
        var scope = CreateScope("Liquid", []);

        var filter = await provider.GetCompletionsAsync(
            new(scope, "{{ value | upc", new(0, "{{ value | upc".Length)),
            CancellationToken.None);
        var tag = await provider.GetCompletionsAsync(
            new(scope, "{% cap", new(0, "{% cap".Length)),
            CancellationToken.None);

        Assert.Contains(filter.Payload!.Items, item =>
            item.Label == "upcase" && item.Kind == ExpressionSymbolKind.Filter);
        Assert.Contains(tag.Payload!.Items, item =>
            item.Label == "capture" && item.Kind == ExpressionSymbolKind.Tag);
    }

    [Fact]
    public async Task JavaScript_validation_ignores_delimiters_inside_strings_and_comments()
    {
        var provider = new JavaScriptExpressionToolingProvider();
        var scope = CreateScope("JavaScript", []);

        var result = await provider.ValidateAsync(
            new(scope, "({ text: '{', other: `[`, value: /* } */ '{' })"),
            CancellationToken.None);

        Assert.Equal(ExpressionToolingOutcomeState.SupportedEmpty, result.State);
        Assert.Empty(result.Payload!.Diagnostics);
    }

    [Fact]
    public async Task JavaScript_validation_reports_balanced_but_invalid_grammar_without_evaluating()
    {
        var provider = new JavaScriptExpressionToolingProvider();
        var scope = CreateScope("JavaScript", []);

        var result = await provider.ValidateAsync(new(scope, "const = 1;"), CancellationToken.None);

        Assert.Equal(ExpressionToolingOutcomeState.Success, result.State);
        var diagnostic = Assert.Single(result.Payload!.Diagnostics);
        Assert.Equal("JavaScript/Syntax", diagnostic.Code);
        Assert.Equal(ExpressionDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.NotNull(diagnostic.Range);
    }

    [Theory]
    [InlineData("return 1;")]
    [InlineData("const value = 1; value")]
    [InlineData("const value = 1;\nif (value > 0) { return value; }\nreturn 0;")]
    [InlineData("return { value: 42 };")]
    [InlineData("{ return 42; }")]
    public async Task JavaScript_validation_accepts_statement_bodies_like_runtime(string source)
    {
        var provider = new JavaScriptExpressionToolingProvider();
        var scope = CreateScope("JavaScript", []);

        var result = await provider.ValidateAsync(new(scope, source), CancellationToken.None);

        Assert.Equal(ExpressionToolingOutcomeState.SupportedEmpty, result.State);
        Assert.Empty(result.Payload!.Diagnostics);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \n\t")]
    public async Task JavaScript_validation_treats_empty_or_whitespace_source_as_unbound(string source)
    {
        var provider = new JavaScriptExpressionToolingProvider();
        var result = await provider.ValidateAsync(new(CreateScope("JavaScript", []), source), CancellationToken.None);

        Assert.Equal(ExpressionToolingOutcomeState.SupportedEmpty, result.State);
        Assert.Empty(result.Payload!.Diagnostics);
    }

    [Theory]
    [InlineData("// A comment is not a value.")]
    [InlineData("/* A comment is not a value. */")]
    public async Task JavaScript_validation_rejects_comment_only_bindings(string source)
    {
        var provider = new JavaScriptExpressionToolingProvider();
        var result = await provider.ValidateAsync(new(CreateScope("JavaScript", []), source), CancellationToken.None);

        Assert.Equal(ExpressionToolingOutcomeState.Success, result.State);
        var diagnostic = Assert.Single(result.Payload!.Diagnostics);
        Assert.Equal("JavaScript/Syntax", diagnostic.Code);
        Assert.Equal("JavaScript expression must evaluate to a value.", diagnostic.Message);
    }

    [Fact]
    public async Task JavaScript_statement_diagnostics_use_authored_line_positions_and_never_execute()
    {
        var provider = new JavaScriptExpressionToolingProvider();
        var scope = CreateScope("JavaScript", []);
        var result = await provider.ValidateAsync(
            new(scope, "throw new Error('must not execute');\nconst value = ;"), CancellationToken.None);

        var diagnostic = Assert.Single(result.Payload!.Diagnostics);
        Assert.Equal("JavaScript/Syntax", diagnostic.Code);
        Assert.Equal(1, diagnostic.Range!.Value.Start.Line);
        Assert.Equal(14, diagnostic.Range!.Value.Start.Character);
    }

    // Spec 1208 FR-007a: 'complete' is a reserved built-in name in every JavaScript surface, input bindings included.
    [Theory]
    [InlineData("const complete = 1; return complete;")]
    [InlineData("let { complete } = { complete: 1 }; return 1;")]
    [InlineData("const [complete] = [1]; return 1;")]
    [InlineData("function complete() { return 1; }\nreturn complete();")]
    [InlineData("class complete {}\nreturn 1;")]
    [InlineData("(complete => complete)(1)")]
    [InlineData("(function (a, complete = 2) { return a; })(1)")]
    [InlineData("(function complete() { return 1; })()")]
    [InlineData("try { return 1; } catch (complete) { return 2; }")]
    public async Task JavaScript_validation_refuses_a_binding_that_declares_complete(string source)
    {
        var provider = new JavaScriptExpressionToolingProvider();

        var result = await provider.ValidateAsync(new(CreateScope("JavaScript", []), source), CancellationToken.None);

        Assert.Equal(ExpressionToolingOutcomeState.Success, result.State);
        var diagnostic = Assert.Single(result.Payload!.Diagnostics);
        Assert.Equal("JavaScript/ReservedName", diagnostic.Code);
        Assert.Equal(ExpressionDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.NotNull(diagnostic.Range);
    }

    // Spec 1223 FR-017, FR-018: .NET types and PascalCase invocations are refused under the default JSON-only strategy.
    [Theory]
    [InlineData("TimeSpan.FromHours(1)", "TimeSpan.FromHours(1)")]
    [InlineData("args.items.Where(x => x)", "args.items.Where(x => x)")]
    public async Task JavaScript_validation_refuses_dotnet_usage(string source, string quoted)
    {
        var provider = new JavaScriptExpressionToolingProvider(new JavaScriptDotNetUsageAnalyzer());

        var result = await provider.ValidateAsync(new(CreateScope("JavaScript", []), source), CancellationToken.None);

        var diagnostic = Assert.Single(result.Payload!.Diagnostics);
        Assert.Equal("JavaScript/DotNetMemberUsage", diagnostic.Code);
        Assert.Equal(ExpressionDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains($"'{quoted}'", diagnostic.Message, StringComparison.Ordinal);
        Assert.NotNull(diagnostic.Range);
    }

    // Spec 1223 FR-027: a declaration that hides a built-in, a namespace root or an unused read root warns.
    [Theory]
    [InlineData("const newGuid = 1; return newGuid;", "newGuid")]
    [InlineData("const input = 1; return input;", "input")]
    [InlineData("const acme = 1; return acme;", "acme")]
    public async Task JavaScript_validation_warns_on_a_shadowed_platform_name(string source, string name)
    {
        var provider = new JavaScriptExpressionToolingProvider(
            new JavaScriptDotNetUsageAnalyzer(),
            [new JavaScriptHostFunctionDeclaration("acme.lookup", _ => default)]);

        var result = await provider.ValidateAsync(new(CreateScope("JavaScript", []), source), CancellationToken.None);

        var diagnostic = Assert.Single(result.Payload!.Diagnostics);
        Assert.Equal("JavaScript/ShadowedFunction", diagnostic.Code);
        Assert.Equal(ExpressionDiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains($"'{name}'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("args.order.OrderId")]
    [InlineData("new Intl.DateTimeFormat('en-GB').format(new Date())")]
    [InlineData("newGuid()")]
    public async Task JavaScript_validation_accepts_json_reads_and_native_calls(string source)
    {
        var provider = new JavaScriptExpressionToolingProvider(new JavaScriptDotNetUsageAnalyzer());

        var result = await provider.ValidateAsync(new(CreateScope("JavaScript", []), source), CancellationToken.None);

        Assert.Empty(result.Payload!.Diagnostics);
    }

    [Theory]
    [InlineData("({ complete: true })")]
    [InlineData("const { complete: done } = { complete: 1 }; return done;")]
    [InlineData("args.complete")]
    [InlineData("const completed = 1; return completed;")]
    public async Task JavaScript_validation_accepts_complete_as_a_property_name(string source)
    {
        var provider = new JavaScriptExpressionToolingProvider();

        var result = await provider.ValidateAsync(new(CreateScope("JavaScript", []), source), CancellationToken.None);

        Assert.Equal(ExpressionToolingOutcomeState.SupportedEmpty, result.State);
        Assert.Empty(result.Payload!.Diagnostics);
    }

    [Fact]
    public async Task JavaScript_reserved_name_diagnostic_points_at_the_declaration()
    {
        var provider = new JavaScriptExpressionToolingProvider();

        var result = await provider.ValidateAsync(new(CreateScope("JavaScript", []), "const value = 1;\nconst complete = value;\nreturn complete;"), CancellationToken.None);

        var range = Assert.Single(result.Payload!.Diagnostics).Range!.Value;
        Assert.Equal(1, range.Start.Line);
        Assert.Equal(6, range.Start.Character);
        Assert.Equal(14, range.End.Character);
    }

    [Fact]
    public async Task JavaScript_validation_accepts_anonymous_function_expressions_like_runtime()
    {
        var provider = new JavaScriptExpressionToolingProvider();
        var scope = CreateScope("JavaScript", []);

        var result = await provider.ValidateAsync(
            new(scope, "function () { return 1; }"),
            CancellationToken.None);

        Assert.Equal(ExpressionToolingOutcomeState.SupportedEmpty, result.State);
        Assert.Empty(result.Payload!.Diagnostics);
    }

    [Fact]
    public async Task Liquid_uses_the_parser_for_tag_syntax_without_rendering()
    {
        var provider = new LiquidExpressionToolingProvider();
        var scope = CreateScope("Liquid", []);

        var result = await provider.ValidateAsync(new(scope, "{% if value %}Hello"), CancellationToken.None);

        Assert.Equal(ExpressionToolingOutcomeState.Success, result.State);
        Assert.Equal("Liquid/Syntax", Assert.Single(result.Payload!.Diagnostics).Code);
    }

    [Fact]
    public async Task Providers_rank_expected_result_types_and_Liquid_resolves_multiline_hover()
    {
        var symbols = new ExpressionSymbol[]
        {
            new("string", "alpha", ExpressionSymbolKind.WorkflowInput, new("String")),
            new("number", "amount", ExpressionSymbolKind.WorkflowInput, new("Int32"), "Current amount.")
        };
        var document = new ExpressionAuthoringDocument("doc", "draft", "node", "text", "Liquid", "revision", "Int32");
        var context = new ExpressionAuthoringContext(
            ExpressionToolingContractVersion.V1,
            document,
            "context",
            "catalog",
            symbols,
            new(),
            ExpectedResultType: "Int32");
        var scope = new ExpressionToolingRequestScope(ExpressionToolingContractVersion.V1, document, context);
        var provider = new LiquidExpressionToolingProvider();

        var completions = await provider.GetCompletionsAsync(new(scope, string.Empty, new(0, 0)), CancellationToken.None);
        var hover = await provider.GetHoverAsync(new(scope, "first\namount", new(1, 3)), CancellationToken.None);

        Assert.Equal("amount", completions.Payload!.Items[0].Label);
        Assert.Contains("Current amount.", hover.Payload!.Contents, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Provider_returns_incompatible_for_a_different_expression_type()
    {
        var provider = new JavaScriptExpressionToolingProvider();
        var result = await provider.ValidateAsync(new(CreateScope("Liquid", []), "value"), CancellationToken.None);

        Assert.Equal(ExpressionToolingOutcomeState.Incompatible, result.State);
        Assert.Null(result.Payload);
    }

    private static ExpressionToolingRequestScope CreateScope(string type, IReadOnlyList<ExpressionSymbol> symbols)
    {
        var document = new ExpressionAuthoringDocument("doc", "draft", "node", "text", type, "revision");
        var context = new ExpressionAuthoringContext(ExpressionToolingContractVersion.V1, document, "context", "catalog", symbols, new());
        return new(ExpressionToolingContractVersion.V1, document, context);
    }
}
