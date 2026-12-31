using Elsa.Secrets.Core.Stores;

namespace Elsa.Secrets.Core.Types;

internal sealed class RsaKeySecretTypeProvider : DelegatingSecretTypeProvider
{
    public RsaKeySecretTypeProvider()
        : base(new(
            SecretTypeNames.RsaKey,
            "RSA key",
            "RSA private key or configuration-backed RSA key material.",
            "textarea",
            [SecretStoreNames.Encrypted, SecretStoreNames.Configuration]))
    {
    }
}
