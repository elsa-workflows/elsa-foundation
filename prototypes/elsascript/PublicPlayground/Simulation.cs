using System.Text.Json;
using System.Text.Json.Nodes;
using ElsaScript;
using ElsaScript.Testing;

/// <summary>One simulated company per run. No external I/O or shared mutable business data.</summary>
internal sealed class Simulation(Func<string, Task<string>> interact)
{
    private readonly Dictionary<string, int> stock = new() { ["frame"] = 40, ["motor"] = 12 };
    private readonly HashSet<string> attempted = [];
    private readonly Dictionary<string, string> records = [];

    public static Catalog Library()
    {
        var catalog = new Catalog();
        new ElsaScript.Cli.TextLibrary().Register(catalog);
        new Example.Resilience.Resilience().Register(catalog);
        catalog.Calls.Add("delay", new(new("Unit"), new Shape("Duration")));
        catalog.Help.Add("delay", new(["duration"], "Fast-forward the clock. Try delay(2d).", "Clock"));

        var text = new Shape("String");
        var number = new Shape("Int");
        var flag = new Shape("Bool");
        Shape Fields(params (string Name, Shape Type)[] fields) =>
            Shape.Record(fields.ToDictionary(f => f.Name, f => f.Type));
        void Add(string module, string name, Shape result, Shape input, string parameter, string description) =>
            catalog.Register(new(module, name, module == "HumanTasks" ? "2.0.1" : "1.0.0", new(result, input),
                new([parameter], description, "Simulation"), Activity: name));

        Add("HumanTasks", "requestApproval", Fields(("action",text)), Fields(("title",text),("assignee",text)),
            "task", "Pause until you choose Approve or Reject. Read the result with .action.");
        Add("Plant", "stockOnHand", number, text, "part", "Start each run with 40 frames and 12 motors. Use frame or motor.");
        Add("Plant", "reserveStock", flag, Fields(("part",text),("units",number)), "request",
            "Take units from stock for this run. Returns false if there are too few.");
        Add("Plant", "placeOrder", flag, Fields(("order",text),("units",number),("supplier",text)), "order",
            "Each order fails once. Set the order to outage to fail every attempt.");
        Add("Customers", "lookupCustomer", Fields(("name",text),("tier",text),("credit",number)), text, "id",
            "Try ada for a Gold customer with 1,000 credit, or sam for Standard with 250. Other IDs have no credit.");
        Add("Shipping", "quoteShipping", number, Fields(("units",number),("express",flag)), "shipment",
            "Standard costs 3 per unit. Express costs 8 per unit.");
        Add("Shipping", "shipOrder", text, text, "order", "Create a tracking reference for the order.");
        Add("Messages", "sendEmail", text, Fields(("to",text),("subject",text)), "email",
            "Preview an email in the run log. Nothing is sent.");
        Add("Messages", "postMessage", text, Fields(("channel",text),("text",text)), "message",
            "Preview a channel message in the run log. Nothing is posted.");
        Add("Records", "saveRecord", flag, Fields(("key",text),("value",text)), "record",
            "Store text under a key until the end of this run.");
        Add("Records", "readRecord", text, text, "key", "Read a saved value or return an empty string.");
        return catalog;
    }

    public async Task<Response> Respond(string activity, Invocation call)
    {
        var arg = call.Args[0]!;
        string Field(string name) => arg[name]!.GetValue<string>();
        int Units() => Math.Max(0, arg["units"]!.GetValue<int>());
        object result = activity switch
        {
            "requestApproval" => new { action = await interact(JsonSerializer.Serialize(new { kind = "approval", call }, Playground.Json)) },
            "stockOnHand" => stock.GetValueOrDefault(arg.GetValue<string>()),
            "reserveStock" => Reserve(Field("part"), Units()),
            "placeOrder" => Field("order") != "outage" && !attempted.Add(Field("order")),
            "lookupCustomer" => arg.GetValue<string>() switch
            {
                "ada" => new { name = "Ada", tier = "Gold", credit = 1000 },
                "sam" => new { name = "Sam", tier = "Standard", credit = 250 },
                _ => new { name = "Guest", tier = "Guest", credit = 0 }
            },
            "quoteShipping" => checked(Units() * (arg["express"]!.GetValue<bool>() ? 8 : 3)),
            "shipOrder" => "TRACK-" + arg.GetValue<string>(),
            "sendEmail" => Field("to") + " · " + Field("subject"),
            "postMessage" => "#" + Field("channel") + " · " + Field("text"),
            "saveRecord" => Save(Field("key"), Field("value")),
            "readRecord" => records.GetValueOrDefault(arg.GetValue<string>(), ""),
            _ => throw new InvalidDataException($"No simulation available for {call.Name}.")
        };
        return new(call.Name, call.Args, JsonSerializer.SerializeToElement(result), AfterMs: activity == "stockOnHand" ? 100 : 0);
    }

    private bool Reserve(string part, int units)
    {
        if (units <= 0 || stock.GetValueOrDefault(part) < units) return false;
        stock[part] -= units;
        return true;
    }

    private bool Save(string key, string value)
    {
        records[key] = value;
        return true;
    }
}
