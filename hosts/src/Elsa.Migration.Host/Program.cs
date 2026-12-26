// The Elsa 3 migration host (spec 1236). Wiring: MigrationHost.cs.
using Elsa.Migration.Host;

var builder = MigrationHost.CreateBuilder(args);
var app = MigrationHost.Build(builder);
app.Run();

/// <summary>The host's entry point.</summary>
public partial class Program;
