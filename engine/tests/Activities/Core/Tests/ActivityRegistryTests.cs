using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Activities.Core.Tests;

public sealed class ActivityRegistryTests
{
    [Fact]
    public void Finds_the_latest_registration_in_the_pinned_major()
    {
        var older = Register("Acme.Invoice", "1.1.0");
        var latest = Register("Acme.Invoice", "1.10.0");
        var next = Register("Acme.Invoice", "2.0.0");
        var registry = new ActivityRegistry([latest, next, older]);

        Assert.Same(latest, registry.Find("Acme.Invoice", "1.1.0"));
        Assert.Same(next, registry.Find("Acme.Invoice", "2.0.0"));
        Assert.Same(latest, registry.Find("Acme.Invoice", "1.11.0"));
        Assert.Null(registry.Find("Acme.Invoice", "3.0.0"));
        Assert.Null(registry.Find("Acme.invoice", "1.1.0"));
        Assert.Null(registry.Find("Acme.Invoice", "1.1"));
    }

    [Fact]
    public void Keeps_the_available_version_and_its_host_refusal_distinct()
    {
        var allowed = Register("Acme.Invoice", "1.0.0");
        var refused = Register("Acme.Invoice", "1.1.0", "Invoices need a connection.");
        var registry = new ActivityRegistry([allowed, refused]);

        Assert.Equal("Invoices need a connection.", registry.Find("Acme.Invoice", "1.0.0")?.Unavailable);
    }

    [Fact]
    public void Reads_a_source_once_and_names_it_as_the_provider()
    {
        var published = Register("Acme.Invoice", "1.0.0");
        var source = new TestSource(published);
        var registry = new ActivityRegistry([], [source]);

        Assert.Same(published, Assert.Single(registry.All));
        Assert.Same(published, registry.Find("Acme.Invoice", "1.0.0"));
        Assert.Equal(1, source.Reads);
        Assert.Equal(typeof(TestSource), published.ProvidedBy);
    }

    [Fact]
    public void Refuses_what_only_a_class_can_give()
    {
        var invoice = Register("Acme.Invoice", "1.0.0").Descriptor;

        Assert.Contains("has children, so it needs a class", Refusal(invoice with { Kind = ActivityKind.Composite }), StringComparison.Ordinal);
        Assert.Contains("write a class for another one", Refusal(invoice with { Inputs = [new("Order", "Acme.Order", true)] }), StringComparison.Ordinal);
        Assert.Contains("cannot accept a secret", Refusal(invoice with { Inputs = [new("Pin", "Int32", true, IsCredential: true)] }), StringComparison.Ordinal);
        Assert.Contains("more than one input with key 'Note'", Refusal(invoice with { Inputs = [new("Note", "String", true), new("Note", "Int32", true)] }), StringComparison.Ordinal);

        static string Refusal(ActivityDescriptor descriptor) => Assert.Throws<ArgumentException>(() =>
            new ActivityRegistration(descriptor, (_, _) => throw new InvalidOperationException("Not created."))).Message;
    }

    [Fact]
    public void An_input_is_read_as_its_declared_type_and_a_mistake_names_the_activity()
    {
        var descriptor = Register("Acme.Invoice", "1.0.0").Descriptor with
        {
            Inputs = [new("Amount", "Int32", true), new("Copies", "Int32", false)]
        };
        var inputs = new ActivityInputs(descriptor, new Dictionary<string, object?> { ["Amount"] = 3 });

        Assert.Equal(3, inputs.Get<int>("Amount"));
        Assert.Null(inputs.Get<int?>("Copies"));
        Assert.Equal("Acme.Invoice's input 'Copies' has no value. Read it as Int32?.", Mistake(() => inputs.Get<int>("Copies")));
        Assert.Equal("Acme.Invoice's input 'Amount' is Int32, not String.", Mistake(() => inputs.Get<string>("Amount")));
        Assert.Equal("Acme.Invoice has no input 'Total'.", Mistake(() => inputs.Get<int?>("Total")));

        static string Mistake(Action read) => Assert.Throws<InvalidOperationException>(read).Message;
    }

    [Fact]
    public void A_key_can_have_a_group_between_its_owner_and_its_name() =>
        Assert.NotNull(new ActivityRegistry([Register("Acme.Orders.CreateInvoice", "1.0.0")]).Find("Acme.Orders.CreateInvoice", "1.0.0"));

    [Theory]
    [InlineData("Invoice")]
    [InlineData("Acme.Billing.Orders.Invoice")]
    [InlineData("Acme..Invoice")]
    [InlineData("Acme.orders.Invoice")]
    public void Refuses_a_key_of_another_form(string key) =>
        Assert.Throws<ArgumentException>(() => new ActivityRegistry([Register(key, "1.0.0")]));

    [Fact]
    public void Refuses_invalid_versions_and_duplicate_pins()
    {
        Assert.Throws<ArgumentException>(() => new ActivityRegistry([Register("Acme.Invoice", "1.0")]));
        Assert.Throws<ArgumentException>(() => new ActivityRegistry([Register("Acme.Invoice", "1.0.0"), Register("Acme.Invoice", "1.0.0+build")]));
    }

    [Theory]
    [InlineData(true, true, null)]
    [InlineData(true, false, "No timers.")]
    [InlineData(false, true, "Invoice sequence is missing.")]
    public void A_host_refusal_and_a_missing_capability_both_refuse_the_activity(bool sequence, bool timers, string? expected)
    {
        var services = new ServiceCollection();
        services.AddActivity<Invoice>(activity =>
        {
            activity.UnavailableWhen(_ => sequence ? null : "Invoice sequence is missing.");
            activity.UnavailableWithout(host => host.Timers, "No timers.");
        });
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var registration = Assert.Single(scope.ServiceProvider.GetRequiredService<IActivityRegistry>().All);

        Assert.Equal(expected, registration.UnavailableFor(new(Timers: timers)));
    }

    [Fact]
    public void A_composite_declares_its_result_like_any_activity()
    {
        var services = new ServiceCollection();
        services.AddActivity<Invoice>();
        services.AddActivity<InvoiceBatch>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<IActivityRegistry>();

        var batch = registry.Find("Acme.InvoiceBatch", "1.0.0")!.Descriptor;

        Assert.Equal(registry.Find("Acme.Invoice", "1.2.0")!.Descriptor.Result, batch.Result);
        Assert.Equal("number", Assert.Single(batch.Outputs).Key);
    }

    [Fact]
    public async Task Registers_declared_metadata_and_constructs_a_fresh_activity_in_the_current_scope()
    {
        var services = new ServiceCollection();
        services.AddScoped<InvoiceSequence>();
        services.AddActivity<Invoice>(activity =>
        {
            activity.UsesKeys("invoice");
            activity.UnavailableWhen(scope => scope.GetService<InvoiceSequence>() is null ? "Invoice sequence is missing." : null);
        });
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<IActivityRegistry>();
        var registration = Assert.Single(registry.All);
        Assert.Same(registration, registry.Find("Acme.Invoice", "1.1.0"));

        Assert.Equal("Acme.Invoice", registration.Descriptor.Type);
        Assert.Equal("1.2.0", registration.Descriptor.Version);
        Assert.Equal(ActivityKind.Leaf, registration.Descriptor.Kind);
        Assert.Equal("Calculator", registration.Descriptor.Presentation.Icon);
        Assert.True(Assert.Single(registration.Descriptor.Inputs).Required);
        Assert.Equal("number", Assert.Single(registration.Descriptor.Outputs).Key);
        Assert.Equal("invoice", registration.KeyPrefix);
        Assert.Null(registration.Unavailable);

        var first = Assert.IsAssignableFrom<IActivity>(registration.Create(scope.ServiceProvider));
        var second = Assert.IsAssignableFrom<IActivity>(registration.Create(scope.ServiceProvider));
        Assert.NotSame(first, second);
        var context = new ActivityExecutionContext("run", "invoice", "", 0, "effect");
        Assert.Equal(1, (await first.ExecuteAsync(context)).Result!.Value.GetProperty("number").GetInt32());
        Assert.Equal(2, (await second.ExecuteAsync(context)).Result!.Value.GetProperty("number").GetInt32());
    }

    [Fact]
    public void A_service_refusal_holds_when_the_run_has_the_needed_capability()
    {
        var services = new ServiceCollection().AddActivity<Invoice>(activity =>
        {
            activity.UnavailableWhen(scope => scope.GetService<InvoiceSequence>() is null ? "Invoice sequence is missing." : null);
            activity.UnavailableWithout(host => host.Timers, "Invoices need timers.");
        });
        Assert.Equal("Invoice sequence is missing.", UnavailableFor(timers: true));

        services.AddScoped<InvoiceSequence>();
        Assert.Null(UnavailableFor(timers: true));
        Assert.Equal("Invoices need timers.", UnavailableFor(timers: false));

        string? UnavailableFor(bool timers)
        {
            using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            return Assert.Single(scope.ServiceProvider.GetRequiredService<IActivityRegistry>().All)
                .UnavailableFor(new() { Timers = timers });
        }
    }

    [Fact]
    public void Every_stated_requirement_holds()
    {
        using var provider = new ServiceCollection().AddActivity<Invoice>(activity =>
        {
            activity.UnavailableWhen(_ => null);
            activity.UnavailableWithout(host => host.Timers, "Invoices need timers.");
            activity.UnavailableWithout(host => host.Schedules, "Invoices need schedules.");
        }).BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registration = Assert.Single(scope.ServiceProvider.GetRequiredService<IActivityRegistry>().All);

        Assert.Equal("Invoices need timers.", registration.UnavailableFor(new() { Timers = false }));
        Assert.Equal("Invoices need schedules.", registration.UnavailableFor(new() { Schedules = false }));
        Assert.Null(registration.UnavailableFor(new()));
    }

    [Fact]
    public void A_class_without_attributes_is_described_by_its_public_members()
    {
        var descriptor = Describe<Receipt>();

        Assert.Equal("Elsa.Receipt", descriptor.Type);
        Assert.Equal([("Customer", true), ("Amount", false), ("Note", false)], descriptor.Inputs.Select(input => (input.Key, input.Required)));
        Assert.Equal([("Number", "no", false), ("Reference", "reference", false), ("Total", "total", true)],
            descriptor.Outputs.Select(output => (output.Key, output.Path!, output.IsRequired)));
    }

    [Fact]
    public void A_result_that_is_one_value_has_no_outputs()
    {
        Assert.Empty(Describe<Returns<string>>().Outputs);
        Assert.Empty(Describe<Returns<DateTimeOffset?>>().Outputs);
        Assert.Empty(Describe<Returns<IReadOnlyList<InvoiceResult>>>().Outputs);
        Assert.Empty(Describe<Returns<JsonElement>>().Outputs);
        Assert.Empty(Describe<Returns<Money>>().Outputs);
    }

    [Fact]
    public void A_property_that_hides_another_replaces_it()
    {
        var descriptor = Describe<PrintedReceipt>();

        Assert.Equal(("Content", "String"), Assert.Single(descriptor.Inputs.Select(input => (input.Key, input.Type))));
        Assert.Equal(("Content", "String"), Assert.Single(descriptor.Outputs.Select(output => (output.Key, output.Type))));
    }

    [Fact]
    public void Two_classes_are_versions_of_one_activity_only_when_both_declare_the_key()
    {
        static ActivityRegistration Of(Type type, string key, string version) => new(type, Describe<Receipt>() with { Type = key, Version = version }, _ => null!);

        Assert.Throws<ArgumentException>(() => new ActivityRegistry([Of(typeof(Receipt), "Elsa.Receipt", "1.0.0"), Of(typeof(PrintedReceipt), "Elsa.Receipt", "1.2.0")]));
        Assert.Equal(2, new ActivityRegistry([Of(typeof(Invoice), "Acme.Invoice", "1.2.0"), Of(typeof(InvoiceV2), "Acme.Invoice", "2.0.0")]).All.Count);
    }

    [Theory]
    [InlineData("Acme.Billing", "Acme.SendInvoice")]
    [InlineData("my-shop", "MyShop.SendInvoice")]
    public void A_key_without_a_declaration_names_the_assembly_and_the_class(string assembly, string key) =>
        Assert.Equal(key, ActivityKeyConvention.KeyOf(assembly, "SendInvoice"));

    [Fact]
    public void Refuses_a_property_that_cannot_be_an_input()
    {
        Assert.Contains("TakesService.Sequence", Refusal<TakesService>(), StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_background_work_on_a_class_with_children()
    {
        var refusal = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddActivity<BackgroundBatch>());

        Assert.Contains("declares [Background]", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_input_offers_what_its_own_converter_reads()
    {
        var registration = Assert.Single(new ServiceCollection().AddActivity<Upload>().BuildServiceProvider()
            .GetServices<ActivityRegistration>());

        Assert.Equal(["auto", "4"], registration.Descriptor.Inputs.Single(input => input.Key == "Parts").Options.Select(option => option.Label));
        Assert.Equal(["auto"], registration.Descriptor.Inputs.Single(input => input.Key == "Sizes").Options.Select(option => option.Label));
    }

    [Fact]
    public void Refuses_an_option_that_the_input_cannot_read()
    {
        Assert.Contains("offers 'many'", Refusal<UploadWithUnreadableParts>(), StringComparison.Ordinal);
        Assert.Contains("offers 'auto'", Refusal<UploadWithUnreadableRetries>(), StringComparison.Ordinal);
        Assert.Contains("is not a text or a number", Refusal<UploadWithComboBoxForDate>(), StringComparison.Ordinal);
        Assert.Contains("is sensitive", Refusal<UploadWithComboBoxForSecret>(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_combo_box_takes_numbers_and_lists_of_numbers()
    {
        var inputs = Describe<UploadWithComboBoxForNumbers>().Inputs;

        Assert.All(inputs, input => Assert.Equal([("One", 1)], input.Options.Select(option => (option.Label, option.Value.GetInt32()))));
        Assert.Equal(["Retries", "Sizes"], inputs.Select(input => input.Key));
    }

    [Fact]
    public void An_enum_input_offers_its_members_unless_it_declares_options_or_combines_flags()
    {
        var inputs = Describe<UploadWithEnums>().Inputs.ToDictionary(input => input.Key);

        Assert.Equal([("Never", "Never"), ("When Newer", "WhenNewer")], Offered("Existing"));
        Assert.Equal([("Never", "Never")], Offered("Declared"));
        Assert.Empty(Offered("Provided"));
        Assert.Empty(Offered("Combined"));
        Assert.Equal([("Small", "Small"), ("Extra Large", "ExtraLarge")], Offered("Renamed"));
        Assert.Equal([("Small", "s"), ("Extra Large", "xl")], Offered("Converted"));

        IEnumerable<(string, string?)> Offered(string key) => inputs[key].Options.Select(option => (option.Label, option.Value.GetString()));
    }

    private static string Refusal<TActivity>() where TActivity : class, IActivity =>
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddActivity<TActivity>()).Message;

    private static ActivityDescriptor Describe<TActivity>() where TActivity : class, IActivity =>
        Assert.Single(new ServiceCollection().AddActivity<TActivity>().BuildServiceProvider().GetServices<ActivityRegistration>()).Descriptor;

    private static ActivityRegistration Register(string type, string version, string? unavailable = null) =>
        new(new ActivityDescriptor(type, version, ActivityKind.Leaf, [], [], ["Done"], [], null, false,
            SideEffectProfile.ReplaySafe, false, false, null, new ActivityPresentation("Invoice")),
            (_, _) => throw new InvalidOperationException("Registry queries must not activate an activity."), unavailable);

    private sealed class TestSource(params ActivityRegistration[] published) : IActivitySource
    {
        public int Reads { get; private set; }

        public IEnumerable<ActivityRegistration> Activities()
        {
            Reads++;
            return published;
        }
    }

    private sealed class InvoiceSequence
    {
        internal int Next { get; set; }
    }

    [Activity("Acme.Invoice", Icon = "Calculator")]
    [ActivityOutcome("Done")]
    [Version("1.2.0")]
    private class Invoice(InvoiceSequence sequence) : Activity<InvoiceResult>
    {
        [ActivityInput]
        [Required]
        public string Recipient { get; set; } = "Operations";

        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(new InvoiceResult(++sequence.Next)));
    }

    private class Returns<T> : Activity<T>
    {
        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) => throw new NotSupportedException();
    }

    private sealed class Receipt : Returns<ReceiptResult>
    {
        public required string Customer { get; set; }
        public decimal Amount { get; init; } = 10;
        public string? Note { get; set; }

        [ActivityIgnore]
        public string? Trace { get; set; }
        public int Attempts { get; private set; }
        public string Label => $"{Customer} {Attempts}";
        public static int Printed { get; set; }
    }

    private sealed record ReceiptResult(
        [property: JsonPropertyName("no")] int Number,
        string? Reference,
        [property: Output(DisplayName = "Total amount")] decimal? Total,
        [property: Output, ActivityIgnore] string Checksum,
        [property: JsonIgnore] string Internal,
        [property: JsonPropertyName("tax.rate")] decimal TaxRate);

    private class Printed<T> : Returns<T>
    {
        public object? Content { get; set; }
    }

    private sealed class PrintedReceipt : Printed<PrintedResult>
    {
        public new string? Content { get; set; }
    }

    private record PrintedContent(object? Content);

    private sealed record PrintedResult(string Text) : PrintedContent(Text)
    {
        public new string Content => Text;

        [ActivityIgnore]
        public string Text { get; } = Text;
    }

    [Activity("Acme.Invoice"), Version("2.0.0")]
    private sealed class InvoiceV2 : Returns<int>;

    [JsonConverter(typeof(MoneyConverter))]
    private sealed record Money(decimal Amount, string Currency);

    private sealed class MoneyConverter : JsonConverter<Money>
    {
        public override Money Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, Money value, JsonSerializerOptions options) => throw new NotSupportedException();
    }

    private sealed class TakesService : Returns<int>
    {
        public IServiceProvider? Sequence { get; set; }
    }

    [Activity("Acme.InvoiceBatch"), Version("1.0.0")]
    private sealed class InvoiceBatch : CompositeActivity<InvoiceResult>
    {
        public override void Execute(CompositeContext context) => context.Complete(result: JsonSerializer.SerializeToElement(new InvoiceResult(1)));
        public override void OnChildCompleted(CompositeContext context, ChildCompleted child) { }
    }

    [Activity("Acme.BackgroundBatch"), Version("1.0.0"), Background]
    private sealed class BackgroundBatch : CompositeActivity<InvoiceResult>
    {
        public override void Execute(CompositeContext context) => context.Complete();
        public override void OnChildCompleted(CompositeContext context, ChildCompleted child) { }
    }

    private abstract class UploadBase : Activity<InvoiceResult>
    {
        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(new InvoiceResult(1)));
    }

    [Activity("Acme.Upload"), Version("1.0.0")]
    private sealed class Upload : UploadBase
    {
        [ActivityInput(Options = ["auto", "4"]), JsonConverter(typeof(CountConverter))]
        public int? Parts { get; set; }

        [ActivityInput(Options = ["auto"]), JsonConverter(typeof(CountsConverter))]
        public int[] Sizes { get; set; } = [];
    }

    [Activity("Acme.UploadWithUnreadableParts"), Version("1.0.0")]
    private sealed class UploadWithUnreadableParts : UploadBase
    {
        [ActivityInput(Options = ["many"]), JsonConverter(typeof(CountConverter))]
        public int Parts { get; set; }
    }

    [Activity("Acme.UploadWithUnreadableRetries"), Version("1.0.0")]
    private sealed class UploadWithUnreadableRetries : UploadBase
    {
        [ActivityInput(Options = ["auto"])]
        public int Retries { get; set; }
    }

    [Activity("Acme.UploadWithComboBoxForDate"), Version("1.0.0")]
    private sealed class UploadWithComboBoxForDate : UploadBase
    {
        [ActivityInput(UIHint = ActivityInputUIHints.ComboBox)]
        public DateTime Day { get; set; }
    }

    [Activity("Acme.UploadWithComboBoxForNumbers"), Version("1.0.0")]
    private sealed class UploadWithComboBoxForNumbers : UploadBase
    {
        [ActivityInput(UIHint = ActivityInputUIHints.ComboBox), ActivityInputOption("One", 1)]
        public int? Retries { get; set; }

        [ActivityInput(UIHint = ActivityInputUIHints.ComboBox), ActivityInputOption("One", 1)]
        public ICollection<int?>? Sizes { get; set; }
    }

    [Activity("Acme.UploadWithComboBoxForSecret"), Version("1.0.0")]
    private sealed class UploadWithComboBoxForSecret : UploadBase
    {
        [ActivityInput(UIHint = ActivityInputUIHints.ComboBox, IsSensitive = true)]
        public string? Token { get; set; }
    }

    [Activity("Acme.UploadWithEnums"), Version("1.0.0")]
    private sealed class UploadWithEnums : UploadBase
    {
        [ActivityInput]
        public Overwrite? Existing { get; set; }

        [ActivityInput, ActivityInputOption("Never", Overwrite.Never)]
        public Overwrite Declared { get; set; }

        [ActivityInput(OptionsProvider = "acme.overwrite")]
        public Overwrite Provided { get; set; }

        [ActivityInput]
        public FileShare Combined { get; set; }

        [ActivityInput]
        public RenamedSize Renamed { get; set; }

        [ActivityInput]
        public ConvertedSize Converted { get; set; }
    }

    private enum Overwrite { Never, WhenNewer }

    // A run ignores this name, because the enum has no converter of its own.
    private enum RenamedSize { Small, [JsonStringEnumMemberName("xl")] ExtraLarge }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    private enum ConvertedSize { [JsonStringEnumMemberName("s")] Small, [JsonStringEnumMemberName("xl")] ExtraLarge, Largest = ExtraLarge }

    private sealed class CountConverter : JsonConverter<int>
    {
        public override int Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => Count(reader.GetString());
        public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteStringValue($"{value}");
    }

    private sealed class CountsConverter : JsonConverter<int[]>
    {
        public override int[] Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            [.. JsonElement.ParseValue(ref reader).EnumerateArray().Select(count => Count(count.GetString()))];
        public override void Write(Utf8JsonWriter writer, int[] value, JsonSerializerOptions options) => throw new NotSupportedException();
    }

    private static int Count(string? text) =>
        text == "auto" ? 0 : int.TryParse(text, out var count) ? count : throw new JsonException($"'{text}' is not a count.");

    private sealed record InvoiceResult([property: Output(Key = "number")] int Number);
}
