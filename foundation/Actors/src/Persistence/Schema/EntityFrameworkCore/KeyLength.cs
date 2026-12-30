namespace Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
internal static class KeyLength
{
    internal const int Tenant = 64;
    internal const int Digest = 64;
    internal const int Pool = 64;
    internal const int Actor = 191;
    internal const int Name = 256;
    internal const int EventKey = Tenant + 1 + Name;
    internal const int Message = 512;
}
