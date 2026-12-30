using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Core;
using Xunit;
using static Elsa.Workflows.Engine.Actors.RootAdmissionWire;

namespace Elsa.Workflows.Engine.Tests.Actors;

public sealed class ScheduleControlWireTests
{
    [Theory]
    [InlineData(ScheduleControlKind.Set, 0, "ED77E5D13F7996ECB6D7BCA41C0B72A64BC3B74AC6D9AEEB4E98D56D2B89A8E8")]
    [InlineData(ScheduleControlKind.Stop, 1, "A91E03AB23A0409E26AF367A5DD8955465256E53D9080D7327A13C53F6C8D777")]
    public void Stored_controls_keep_their_original_header_and_payload(ScheduleControlKind kind, int code, string fingerprint)
    {
        const string set = """{"Revision":7,"Schedule":{},"Authority":"catalog"}""";
        var intent = ScheduleControlIntent.Managed("orders", "daily", 7, kind, kind == ScheduleControlKind.Set ? set : null);
        var message = intent.Encode("blue", "schedule", new string('A', 64));

        const string prefix = """!engine-direct/1:{"Operation":"schedule-control/7","Creation":1,"EscapedPayload":false,"ExplicitZeroDue":false,"EscapedKind":null,"ScheduleControl":""";
        const string control = """{"Tenant":"blue","ActorType":"schedule","Definition":"orders","Key":"daily","Revision":7,"Kind":""";
        var header = $"{prefix}{control}{code},\"Fingerprint\":\"{fingerprint}\"}}}}";
        Assert.Equal(header, message.Header);
        Assert.Equal(kind == ScheduleControlKind.Set ? set : """{"Revision":7}""", message.Payload);
        Assert.Equal(kind == ScheduleControlKind.Set ? "schedule.set" : "schedule.stop", message.Kind);
        var stored = DurableKeyJson.Read<StoredDirect>(header[DirectPrefix.Length..]);
        ScheduleControlIntent.RequireStored(stored.ScheduleControl!, stored.Operation, message.Kind, message.Payload);
    }

    [Fact]
    public void An_unknown_control_code_cannot_act_as_a_stop()
    {
        var stop = ScheduleControlIntent.Managed("orders", "daily", 7, ScheduleControlKind.Stop, null);
        var message = stop.Encode("blue", "schedule", new string('A', 64));
        var stored = DurableKeyJson.Read<StoredDirect>(message.Header[DirectPrefix.Length..]);
        var unknown = stored.ScheduleControl! with { Kind = (StoredScheduleControlKind)2 };

        var error = Assert.Throws<StoreException>(() =>
            ScheduleControlIntent.RequireStored(unknown, stored.Operation, message.Kind, message.Payload));

        Assert.Equal(Failure.Definite, error.Failure);
    }
}
