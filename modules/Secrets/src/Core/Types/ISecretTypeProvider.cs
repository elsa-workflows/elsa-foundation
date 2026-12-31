using Elsa.Secrets.Core.Management;

namespace Elsa.Secrets.Core.Types;

public interface ISecretTypeProvider
{
    SecretTypeDescriptor Descriptor { get; }
    ValueTask<SecretValidationResult> ValidateCreateAsync(CreateSecretRequest request, CancellationToken cancellationToken = default);
    ValueTask<SecretValidationResult> ValidateRotateAsync(RotateSecretRequest request, string storeName, CancellationToken cancellationToken = default);
}
