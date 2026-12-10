using Microsoft.EntityFrameworkCore;
using PharmacyReservation.BuildingBlocks.Messaging;
using PharmacyReservation.Modules.Orders.Contracts;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.Modules.Orders.Features.SubmitOrderToPharmacy;
using PharmacyReservation.Modules.Orders.Infrastructure;
using PharmacyReservation.Modules.Reservations.Contracts;

namespace PharmacyReservation.Modules.Orders;

internal sealed class OrderPaymentEvents(
    DbContext dbContext,
    IReservationService reservations,
    TimeProvider timeProvider,
    ILogger<OrderPaymentEvents> logger) : IOrderPaymentEvents
{
    public async Task PaymentSucceededAsync(Guid orderId, DateTime paidAt, CancellationToken cancellationToken)
    {
        var order = await dbContext.Orders().SingleAsync(o => o.Id == orderId, cancellationToken);

        if (order.Status != OrderStatus.PendingPayment)
        {
            // E.g. a late payment for an Expired order: refund flow is outside the sample scope (docs/Implementation.md).
            logger.LogWarning(
                "Payment succeeded for order {OrderId} in status {Status}; manual handling required",
                orderId,
                order.Status);
            return;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;

        // Paid through a link that outlived the reservation: the goods are no longer held (DesignDoc 8.3).
        if (!await reservations.IsActiveAsync(orderId, paidAt, cancellationToken))
        {
            order.Expire("Reservation expired before the payment", now);
            order.StartRefund("Paid after the reservation expired", now);
            logger.LogError("Order {OrderId} was paid after its reservation expired and needs a refund", orderId);
            return;
        }

        order.MarkPaid(now);
        dbContext.OutboxMessages().Add(OutboxMessage.Create(
            order.Id,
            SubmitOrderToPharmacyMessage.EventType,
            new SubmitOrderToPharmacyMessage(order.Id),
            now));
    }
}
