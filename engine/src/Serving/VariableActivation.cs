using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Serving;

internal sealed class VariableActivation(Native.INativeStepState state) : IActivityVariables, IDisposable
{
    private readonly object _gate = new();
    private readonly IReadOnlyList<string> _names = Array.AsReadOnly(state.VariableNames.ToArray());
    private Native.INativeStepState? _state = state;
    private string? _refusal;

    internal string? Refusal { get { lock (_gate) return _refusal; } }

    public IReadOnlyList<string> Names
    {
        get
        {
            lock (_gate)
            {
                _ = Current;
                return _names;
            }
        }
    }

    public ActivityVariableRead Read(string name)
    {
        lock (_gate)
        {
            var read = Current.ReadVariable(name);
            _refusal ??= read.Refusal;
            return read.Found ? new(true, JsonSerializer.SerializeToElement(read.Value)) : new(false, default, read.Refusal);
        }
    }

    public bool IsReadOnly(string name)
    {
        lock (_gate) return Current.IsReadOnly(name);
    }

    public void Write(string name, JsonElement value)
    {
        lock (_gate)
        {
            var current = Current;
            const string invalid = "A variable write requires a usable JSON value, which may be explicit null.";
            try
            {
                if (value.ValueKind == JsonValueKind.Undefined) throw Refuse(invalid);
                current.WriteVariable(name, JsonNode.Parse(value.GetRawText()));
            }
            catch (Native.NativeStepStateRefusedException refusal) { throw Refuse(refusal.Message); }
            catch (Exception error) when (error is JsonException or ObjectDisposedException) { throw Refuse(invalid); }
        }
    }

    public void Dispose()
    {
        lock (_gate) _state = null;
    }

    private Native.INativeStepState Current => _state ?? throw new InvalidOperationException("The variable invocation has ended.");

    private InvalidOperationException Refuse(string reason)
    {
        _refusal ??= reason;
        return new InvalidOperationException(reason);
    }
}
