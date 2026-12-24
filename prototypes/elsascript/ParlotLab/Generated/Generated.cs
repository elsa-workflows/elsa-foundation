namespace Lab;

public sealed record Site(string Name, int From, int To, Site[] Children);
public static partial class Generated
{
    public static partial bool TryParse(string input, out Site result, out (int Offset, int Line, int Column) failure);
}
