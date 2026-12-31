using System.Reflection;
using CShells.Lifecycle;
using Elsa.Workflows.Engine.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class StuckEngineTests
{
    /// <summary>Ending the process would end this test run too.</summary>
    [Fact]
    public void An_engine_that_a_reload_replaced_stays_behind_and_leaves_the_process_running()
    {
        var log = new Log();

        new StuckEngine(log, Shell(generation: 1), Registry(active: Shell(generation: 2))).End("The node did not stop.");

        Assert.Equal(LogLevel.Critical, log.Level);
        Assert.Contains("The node did not stop.", log.Message, StringComparison.Ordinal);
    }

    private static IShell Shell(int generation) => Answer.Create<IShell>(ShellDescriptor.Create("default", generation));

    private static IShellRegistry Registry(IShell active) => Answer.Create<IShellRegistry>(active);

    /// <summary>Answers every member of an interface with one value.</summary>
    public class Answer : DispatchProxy
    {
        private object? _value;

        public static T Create<T>(object value) where T : class
        {
            var proxy = DispatchProxy.Create<T, Answer>();
            ((Answer)(object)proxy)._value = value;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => _value;
    }

    private sealed class Log : ILogger<StuckEngine>
    {
        public LogLevel? Level { get; private set; }
        public string Message { get; private set; } = "";
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            (Level, Message) = (logLevel, formatter(state, exception));
    }
}
