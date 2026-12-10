using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PharmacyReservation.BuildingBlocks.Messaging;
using PharmacyReservation.Modules.Orders.Contracts;
using PharmacyReservation.Modules.Payments.Domain;
using PharmacyReservation.Modules.Payments.Infrastructure;
using PharmacyReservation.Modules.Payments.Integration;
using PharmacyReservation.SharedKernel.Cqrs;

namespace PharmacyReservation.Modules.Payments.Features.ProcessPaymentWebhook;

/// <summary>Processes a stored payment webhook (run by the Inbox processor in the Worker).</summary>
public sealed record ProcessPaymentWebhookCommand(Guid InboxMessageId) : ICommand<Unit>;

/// <summary>
/// Verifies the payment data and applies the result. Payment, order status, status history,
/// the Outbox entry and the Inbox entry are saved in one transaction (DesignDoc 4.4).
/// </summary>
internal sealed class ProcessPaymentWebhookHandler(
    DbContext dbContext,
    IOrderPaymentEvents orderPaymentEvents,
    TimeProvider timeProvider,
    ILogger<ProcessPaymentWebhookHandler> logger) : ICommandHandler<ProcessPaymentWebhookCommand, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ProcessPaymentWebhookCommand command, CancellationToken cancellationToken)
    {
        var message = await dbContext.WebhookInbox().SingleAsync(m => m.Id == command.InboxMessageId, cancellationToken);
        var payload = JsonSerializer.Deserialize<PaymentWebhookPayload>(message.Payload, JsonSerializerOptions.Web)!;

        var payment = await dbContext.Payments().SingleOrDefaultAsync(p => p.Id == payload.MerchantReference, cancellationToken);
        if (payment is null)
        {
            return Error.NotFound("Payment.NotFound", $"Payment {payload.MerchantReference} does not exist.");
        }

        if (payment.ExternalPaymentId is not null && payment.ExternalPaymentId != payload.PaymentId)
        {
            return Error.Validation(
                "Payment.ExternalIdMismatch",
                $"Webhook refers to {payload.PaymentId}, payment {payment.Id} is {payment.ExternalPaymentId}.");
        }

        if (payment.Amount != payload.Amount || !string.Equals(payment.Currency, payload.Currency, StringComparison.OrdinalIgnoreCase))
        {
            return Error.Validation(
                "Payment.AmountMismatch",
                $"Webhook amount {payload.Amount} {payload.Currency} does not match {payment.Amount} {payment.Currency}.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;

        if (payment.IsFinal)
        {
            // The provider says it took the money for an attempt we closed as failed. Not safe to resolve
            // automatically (the customer may already be paying again), and it must not disappear.
            if (payload.EventType == PaymentWebhookEventTypes.Succeeded && payment.Status != PaymentStatus.Succeeded)
            {
                var error = $"Payment.SucceededAfterFailure: provider reports success for payment {payment.Id} " +
                    $"of order {payment.OrderId}, which is {payment.Status}.";
                logger.LogError("Operator attention needed. {Error}", error);

                // Saved here rather than returned as a failed Result, which would discard the flag.
                payment.FlagForReview(now);
                message.MarkFailedPermanently(error);
                await dbContext.SaveChangesAsync(cancellationToken);
                return Unit.Value;
            }

            // A repeated or out-of-order event that changes nothing.
            logger.LogInformation("Payment {PaymentId} is already {Status}, webhook ignored", payment.Id, payment.Status);
        }
        else
        {
            // The provider's id may be missing locally if the response to CreatePayment was lost.
            payment.AssignExternalId(payload.PaymentId, now);

            switch (payload.EventType)
            {
                case PaymentWebhookEventTypes.Succeeded:
                    // The payment time decides between submitting and refunding; without it, do not guess.
                    if (payload.OccurredAt == default)
                    {
                        return Error.Validation("Webhook.MissingTimestamp", $"Success of payment {payment.Id} has no occurredAt.");
                    }

                    payment.MarkSucceeded(now);
                    await orderPaymentEvents.PaymentSucceededAsync(payment.OrderId, payload.OccurredAt.UtcDateTime, cancellationToken);
                    break;

                case PaymentWebhookEventTypes.Failed:
                    // The order stays PendingPayment: the customer may retry until the reservation expires.
                    payment.MarkFailed("Payment rejected by provider.", now);
                    break;

                case PaymentWebhookEventTypes.Canceled:
                    // Closes the attempt, so the customer can start a new one instead of getting a dead URL.
                    payment.MarkCanceled(now);
                    break;

                default:
                    return Error.Validation("Webhook.UnknownEventType", $"Unsupported event type '{payload.EventType}'.");
            }
        }

        message.MarkProcessed(now);
        await dbContext.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}
