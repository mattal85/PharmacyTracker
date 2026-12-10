using Microsoft.EntityFrameworkCore;
using PharmacyReservation.BuildingBlocks.Messaging;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.Modules.Orders.Infrastructure;
using PharmacyReservation.Modules.Pharmacies.Contracts;
using PharmacyReservation.Modules.Reservations.Contracts;
using PharmacyReservation.SharedKernel.Cqrs;

namespace PharmacyReservation.Modules.Orders.Features.SubmitOrderToPharmacy;

/// <summary>Outbox payload written when an order is paid (DesignDoc 4.4: Outbox message <c>SubmitOrder</c>).</summary>
public sealed record SubmitOrderToPharmacyMessage(Guid OrderId)
{
    public const string EventType = "SubmitOrder";
}

/// <summary>Hands a paid order over to the pharmacy (run by the Outbox processor in the Worker, DesignDoc 4.5).</summary>
public sealed record SubmitOrderToPharmacyCommand(Guid OutboxMessageId) : ICommand<Unit>;

internal sealed class SubmitOrderToPharmacyHandler(
    DbContext dbContext,
    IReservationService reservations,
    IPharmacyGateway pharmacies,
    TimeProvider timeProvider,
    ILogger<SubmitOrderToPharmacyHandler> logger) : ICommandHandler<SubmitOrderToPharmacyCommand, Unit>
{
    public async Task<Result<Unit>> HandleAsync(SubmitOrderToPharmacyCommand command, CancellationToken cancellationToken)
    {
        var message = await dbContext.OutboxMessages().SingleAsync(m => m.Id == command.OutboxMessageId, cancellationToken);
        var data = message.ReadPayload<SubmitOrderToPharmacyMessage>();
        var order = await dbContext.Orders().SingleAsync(o => o.Id == data.OrderId, cancellationToken);

        // Outbox delivery is at-least-once: an already submitted order is a no-op.
        if (order.Status == OrderStatus.Paid)
        {
            var externalReservationId = await reservations.GetConfirmedExternalReservationIdAsync(order.Id, cancellationToken);
            if (externalReservationId is null)
            {
                return Error.Failure("Reservation.NotConfirmed", $"Order {order.Id} has no confirmed reservation.");
            }

            // A transient failure throws, so the Outbox processor retries with the same idempotency key.
            var submission = await pharmacies.SubmitOrderAsync(
                order.PharmacyId,
                order.Id,
                externalReservationId,
                $"submit-{order.Id:N}",
                cancellationToken);

            var now = timeProvider.GetUtcNow().UtcDateTime;
            if (submission.IsAccepted)
            {
                await reservations.MarkConsumedAsync(order.Id, cancellationToken);
                order.MarkSubmittedToPharmacy(now);
            }
            else
            {
                // A final refusal: retrying would not change it, the customer gets the money back.
                order.StartRefund($"Pharmacy rejected the order: {submission.RejectionReason}", now);
                logger.LogError("Order {OrderId} was rejected by the pharmacy and needs a refund", order.Id);
            }
        }

        message.MarkProcessed(timeProvider.GetUtcNow().UtcDateTime);
        await dbContext.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}
