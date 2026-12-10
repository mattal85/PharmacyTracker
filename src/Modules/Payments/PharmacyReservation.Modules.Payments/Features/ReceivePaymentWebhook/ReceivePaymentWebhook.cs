using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PharmacyReservation.BuildingBlocks.Messaging;
using PharmacyReservation.BuildingBlocks.Persistence;
using PharmacyReservation.Modules.Payments.Integration;
using PharmacyReservation.SharedKernel.Cqrs;

namespace PharmacyReservation.Modules.Payments.Features.ReceivePaymentWebhook;

/// <summary>
/// Accepts a payment webhook: verifies the signature and stores it in WebhookInbox.
/// Business processing happens asynchronously in the Worker (ProcessPaymentWebhook, ADR-010).
/// </summary>
public sealed record ReceivePaymentWebhookCommand(string Payload, string? Signature) : ICommand<Unit>;

internal sealed class ReceivePaymentWebhookHandler(
    DbContext dbContext,
    IOptions<PaymentsOptions> options,
    TimeProvider timeProvider) : ICommandHandler<ReceivePaymentWebhookCommand, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ReceivePaymentWebhookCommand command, CancellationToken cancellationToken)
    {
        if (!WebhookSignature.IsValid(command.Payload, command.Signature, options.Value.WebhookSecret))
        {
            return Error.Unauthorized("Webhook.InvalidSignature", "Webhook signature is missing or invalid.");
        }

        PaymentWebhookPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<PaymentWebhookPayload>(command.Payload, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            payload = null;
        }

        if (payload is null || string.IsNullOrWhiteSpace(payload.EventId) || string.IsNullOrWhiteSpace(payload.EventType))
        {
            return Error.Validation("Webhook.InvalidPayload", "Webhook payload is malformed.");
        }

        var alreadyReceived = await dbContext.WebhookInbox().AnyAsync(
            m => m.Source == PaymentsModule.WebhookSource && m.ExternalEventId == payload.EventId,
            cancellationToken);

        if (alreadyReceived)
        {
            return Unit.Value;
        }

        dbContext.WebhookInbox().Add(WebhookInboxMessage.Receive(
            PaymentsModule.WebhookSource,
            payload.EventId,
            payload.EventType,
            command.Payload,
            timeProvider.GetUtcNow().UtcDateTime));

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.IsUniqueConstraintViolation())
        {
            // The same event was delivered concurrently and stored by another request.
        }

        return Unit.Value;
    }
}
