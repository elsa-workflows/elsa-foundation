using Elsa.Workflows.Engine.Model.Scopes.Checks;

var failures = 0;
foreach (var (name, run) in ScopeChecks.All().Concat(StoredScopeChecks.All().Select(check => ("stored state: " + check.Name, check.Run))))
{
    try
    {
        run();
        Console.WriteLine("PASS " + name);
    }
    catch (Exception failure)
    {
        failures++;
        Console.WriteLine($"FAIL {name}: {failure.Message}");
    }
}

if (failures == 0) return 0;
Console.Error.WriteLine($"{failures} scope check(s) failed.");
return 1;
