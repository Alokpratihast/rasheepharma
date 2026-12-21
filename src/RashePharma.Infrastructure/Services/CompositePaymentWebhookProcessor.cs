using RashePharma.Application.Interfaces.Services;
using RashePharma.Domain.Entities;

namespace RashePharma.Infrastructure.Services;

/// <summary>
/// Routes durable inbox events to provider handlers registered in dependency injection.
/// Adding a gateway requires registering its handler, not changing this dispatcher.
/// </summary>
public sealed class CompositePaymentWebhookProcessor : IPaymentWebhookProcessor
{
    private readonly IReadOnlyDictionary<string, IPaymentProviderWebhookProcessor> _processors;

    public CompositePaymentWebhookProcessor(
        IEnumerable<IPaymentProviderWebhookProcessor> processors)
    {
        ArgumentNullException.ThrowIfNull(processors);

        var registered = new Dictionary<string, IPaymentProviderWebhookProcessor>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var processor in processors)
        {
            ArgumentNullException.ThrowIfNull(processor);

            if (string.IsNullOrWhiteSpace(processor.ProviderName))
                throw new InvalidOperationException(
                    "A payment webhook processor must declare a provider name.");

            if (!registered.TryAdd(processor.ProviderName.Trim(), processor))
                throw new InvalidOperationException(
                    $"More than one payment webhook processor is registered for '{processor.ProviderName}'.");
        }

        _processors = registered;
    }

    public Task ProcessAsync(
        PaymentWebhookEvent webhookEvent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(webhookEvent);

        if (string.IsNullOrWhiteSpace(webhookEvent.Provider))
            throw new NotSupportedException("Payment webhook provider is missing.");

        if (!_processors.TryGetValue(webhookEvent.Provider.Trim(), out var processor))
            throw new NotSupportedException(
                $"Payment provider '{webhookEvent.Provider}' is not supported.");

        return processor.ProcessAsync(webhookEvent, cancellationToken);
    }
}
