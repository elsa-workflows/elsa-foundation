using Kernel.Foundation.Contracts;
using Kernel.Native;
using Xunit;

using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

// The installed activity writes to the process console. Restore it before another test can use it.
[Collection(nameof(WriteLineConsoleCollection))]
public sealed class WriteLineBoundInputExecutionTests
{
    [Fact]
    public async Task WriteLine_hydrates_plain_text_without_an_argument_or_memory_wrapper()
    {
        var line = Compiled.WriteLine("line", Compiled.Literal("text", "Hello World!", "String"));
        var workflow = MapPrototype(Compiled.Executable(line));
        using var writer = new StringWriter();

        var originalOutput = Console.Out;
        try
        {
            Console.SetOut(writer);
            var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions());
            Assert.Equal(ActorStatus.Finished, turn.Status);
        }
        finally
        {
            Console.SetOut(originalOutput);
        }

        var output = writer.ToString();
        Assert.Equal("Hello World!", output.Trim());
    }
}

[CollectionDefinition(nameof(WriteLineConsoleCollection), DisableParallelization = true)]
public sealed class WriteLineConsoleCollection;
