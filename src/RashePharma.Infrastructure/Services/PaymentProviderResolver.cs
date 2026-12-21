using RashePharma.Application.Interfaces.Services;

namespace RashePharma.Infrastructure.Services;

/// <summary>
/// Builds an immutable, case-insensitive provider registry from DI registrations.
/// Registering another IPaymentProvider makes it available without changing
/// payment orchestration code.
/// </summary>
public sealed class PaymentProviderResolver : IPaymentProviderResolver
{
    private readonly IReadOnlyDictionary<string, IPaymentProvider> _providers;

    public PaymentProviderResolver(IEnumerable<IPaymentProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);

        var registered = new Dictionary<string, IPaymentProvider>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var provider in providers)
        {
            ArgumentNullException.ThrowIfNull(provider);

            if (string.IsNullOrWhiteSpace(provider.ProviderName))
                throw new InvalidOperationException(
                    "A payment provider must declare a non-empty provider name.");

            var key = provider.ProviderName.Trim();
            if (!registered.TryAdd(key, provider))
                throw new InvalidOperationException(
                    $"More than one payment provider is registered for '{key}'.");
        }

        _providers = registered;
    }

    public IPaymentProvider GetRequired(string providerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);

        if (_providers.TryGetValue(providerName.Trim(), out var provider))
            return provider;

        throw new NotSupportedException(
            $"Payment provider '{providerName}' is not registered.");
    }
}
