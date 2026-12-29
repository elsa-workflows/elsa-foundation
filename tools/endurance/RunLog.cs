namespace Elsa.Endurance;

/// <summary>Writes what happens in a run to the console and to a file, so that a finding can be compared with the faults around it.</summary>
internal sealed class RunLog : IDisposable
{
    private readonly StreamWriter _file;

    public RunLog(string folder)
    {
        Directory.CreateDirectory(folder);
        _file = new StreamWriter(Path.Combine(folder, "events.log")) { AutoFlush = true };
    }

    public void Write(string text)
    {
        var line = $"{DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss.fff} {text}";
        lock (_file)
        {
            _file.WriteLine(line);
            Console.WriteLine(line);
        }
    }

    public void Dispose() => _file.Dispose();
}
