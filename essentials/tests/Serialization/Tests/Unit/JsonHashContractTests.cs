using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Elsa.Serialization.Core;
using Xunit;

namespace Elsa.Serialization.Tests.Unit;

public sealed class JsonHashContractTests
{
    [Fact]
    public void A_contract_gives_the_hash_of_the_hash_input()
    {
        var contract = JsonHashInput.CreateContract<Order>();
        var order = new Order("A-1", OrderState.Paid, 12.50m, [new("pen", 2)], Note: null);
        var noted = order with { Note = "caf\u00e9" };

        Assert.Equal(JsonHashInput.Hash(order), contract.Hash(order));
        Assert.Equal(JsonHashInput.Hash(noted), contract.Hash(noted));
        Assert.NotEqual(contract.Hash(order), contract.Hash(noted));
    }

    [Fact]
    public async Task A_dropped_contract_keeps_no_unloadable_type_alive()
    {
        var type = HashWithContractOfUnloadableType();
        // .NET keeps reflection member accessors for one second and drops them at its next use of that cache.
        await Task.Delay(TimeSpan.FromMilliseconds(1500));
        _ = JsonSerializer.SerializeToElement(new Line("canary", 1), new JsonSerializerOptions { TypeInfoResolver = new DefaultJsonTypeInfoResolver() });
        for (var round = 0; round < 12; round++) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }

        Assert.False(type.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference HashWithContractOfUnloadableType()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("UnloadableHashContract"), AssemblyBuilderAccess.RunAndCollect);
        var builder = assembly.DefineDynamicModule("contract").DefineType("UnloadableOrder", TypeAttributes.Public | TypeAttributes.Class);
        builder.DefineDefaultConstructor(MethodAttributes.Public);
        var getter = builder.DefineMethod("get_Name", MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig, typeof(string), Type.EmptyTypes);
        var body = getter.GetILGenerator();
        body.Emit(OpCodes.Ldstr, "Ada");
        body.Emit(OpCodes.Ret);
        builder.DefineProperty("Name", PropertyAttributes.None, typeof(string), null).SetGetMethod(getter);
        var type = builder.CreateType();
        var contract = typeof(JsonHashInput).GetMethod(nameof(JsonHashInput.CreateContract))!.MakeGenericMethod(type).Invoke(null, null)!;
        var hash = contract.GetType().GetMethod(nameof(JsonHashContract<object>.Hash))!.Invoke(contract, [Activator.CreateInstance(type)]);
        Assert.Equal(JsonHashInput.HashJson("""{"name":"Ada"}"""), hash);
        return new WeakReference(type);
    }

    private enum OrderState { Open, Paid }

    private sealed record Line(string Item, int Count);

    private sealed record Order(string Id, OrderState State, decimal Total, IReadOnlyList<Line> Lines, string? Note);
}
