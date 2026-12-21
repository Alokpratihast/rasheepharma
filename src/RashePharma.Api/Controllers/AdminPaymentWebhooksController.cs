using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using RashePharma.Application.Interfaces.Repositories;

namespace RashePharma.Api.Controllers;

[ApiController]
[Route("api/admin/payment-webhooks")]
[Authorize(Roles = "Admin")]
public sealed class AdminPaymentWebhooksController : ControllerBase
{
    private readonly IPaymentWebhookEventRepository _repository;

    public AdminPaymentWebhooksController(IPaymentWebhookEventRepository repository) =>
        _repository = repository;

    [HttpGet]
    public async Task<IActionResult> GetRecent(
        [FromQuery] int take = 100,
        [FromQuery] string? status = null,
        CancellationToken cancellationToken = default)
    {
        if (take is < 1 or > 500)
            return BadRequest(new { message = "take must be between 1 and 500." });

        var events = await _repository.GetRecentAsync(take, status, cancellationToken);
        return Ok(events.Select(item => new
        {
            item.Id,
            item.Provider,
            item.ProviderEventId,
            item.EventType,
            item.ProviderResourceId,
            item.Status,
            item.AttemptCount,
            item.ReceivedAtUtc,
            item.NextAttemptAtUtc,
            item.ProcessingStartedAtUtc,
            item.ProcessedAtUtc,
            item.LastAttemptAtUtc,
            item.LastError,
            item.CorrelationId,
            item.ManualRetryCount,
            item.LastManualRetryBy,
            item.LastManualRetryAtUtc
        }));
    }

    [HttpPost("{id:long}/retry")]
    public async Task<IActionResult> Retry(long id, CancellationToken cancellationToken)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.Identity?.Name ?? "unknown-admin";
        var retried = await _repository.RetryAsync(id, actor, cancellationToken);
        return retried
            ? Accepted(new { message = "Webhook event queued for retry.", id })
            : NotFound(new { message = "Webhook event was not found or cannot be retried." });
    }
}
