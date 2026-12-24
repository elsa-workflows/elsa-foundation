namespace Elsa.Secrets.Core.Encryption;

public interface ISecretValueProtector
{
    string Protect(string value);
    string Unprotect(string protectedValue);
}
